using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Live preview of the voice settings: while the voice-enhancement dialog is open, the preview video is played without the
/// voice track and this player plays the voice track itself – rendered by FFmpeg with exactly the export filter chain and
/// streamed as PCM to the sound card (winmm waveOut). When a setting changes, the stream is restarted at the current
/// position, so changes are heard after a fraction of a second.
/// </summary>
public sealed class LiveVoicePlayer : IDisposable
{
    private const int Rate = 48000, Channels = 2, BytesPerFrame = 4;
    private const int BufferBytes = Rate / 10 * BytesPerFrame; // 100 ms
    private const int BufferCount = 4;

    private Process? _process;
    private Thread? _thread;
    private volatile bool _stop;
    private IntPtr _wave;
    private double _from;
    private readonly object _lock = new();
    private string? _scriptPath;
    private readonly StringBuilder _errors = new();
    private long _bytesRead;

    /// <summary>Raised (on a background thread) when FFmpeg could not produce the voice – with its error message.</summary>
    public event Action<string>? Failed;

    public bool IsRunning => _thread is { IsAlive: true };

    /// <summary>Timeline position that is audible right now (NaN while not playing).</summary>
    public double Position
    {
        get
        {
            lock (_lock)
            {
                if (_wave == IntPtr.Zero) return double.NaN;
                var t = new MMTIME { wType = TIME_BYTES };
                if (waveOutGetPosition(_wave, ref t, Marshal.SizeOf<MMTIME>()) != 0) return double.NaN;
                return _from + t.value / (double)(Rate * BytesPerFrame);
            }
        }
    }

    /// <summary>
    /// Starts the voice track at timeline time <paramref name="from"/>. Playback begins when <paramref name="clock"/>
    /// (a thread-safe estimate of the video position) reaches <paramref name="from"/>, so voice and picture start together.
    /// Returns false if there is no voice to play from there.
    /// </summary>
    public bool Start(Project project, double from, bool bypass, Func<double> clock)
    {
        Stop();
        var args = BuildArguments(project, from, bypass, out _scriptPath);
        if (args == null) return false;
        _from = from;
        _stop = false;
        var p = new Process { StartInfo = Ffmpeg.NewStartInfo(args) };
        p.StartInfo.RedirectStandardError = true;
        lock (_errors) _errors.Clear();
        _bytesRead = 0;
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_errors) _errors.AppendLine(e.Data); };
        p.Start();
        p.BeginErrorReadLine();
        _process = p;
        var stream = p.StandardOutput.BaseStream;
        _thread = new Thread(() => Run(stream, from, clock)) { IsBackground = true, Name = "Live voice", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        return true;
    }

    public void Stop()
    {
        _stop = true;
        try { _process?.Kill(true); } catch { /* already exited */ }
        _thread?.Join(1500);
        _thread = null;
        _process?.Dispose();
        _process = null;
        if (_scriptPath != null) { try { File.Delete(_scriptPath); } catch { /* in use */ } _scriptPath = null; }
    }

    public void Dispose() => Stop();

    // ---------------- FFmpeg ----------------

    /// <summary>The voice track from <paramref name="from"/> on, mixed to 48 kHz stereo 16-bit PCM on stdout.</summary>
    private static List<string>? BuildArguments(Project project, double from, bool bypass, out string? scriptPath)
    {
        scriptPath = null;
        var layout = TimelineMath.Layout(project.VideoClips);
        double total = TimelineMath.VideoDuration(layout);
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error" };
        var g = new StringBuilder();
        var labels = new List<string>();
        int input = 0;
        foreach (var seg in VoiceMath.Layout(project, layout))
        {
            var v = seg.Voice;
            var src = project.FindSource(v.SourceId);
            double end = Math.Min(seg.End, total);
            if (end <= from + 0.02 || src == null || !File.Exists(src.Path) || v.StreamIndex >= src.AudioStreams.Count || v.Volume <= 0.001) continue;
            double skip = Math.Max(0, from - seg.Start);
            double srcFrom = seg.SrcIn + skip;
            double dur = end - seg.Start - skip;
            if (dur < 0.02) continue;
            var (fi, fo) = RenderService.VoiceFades(seg, layout);
            fi = skip > 0.001 ? 0 : Math.Min(fi, dur / 2);
            fo = Math.Min(fo, dur / 2);
            double pre = RenderService.VoicePreRoll(v, srcFrom);
            args.AddRange(["-ss", Ffmpeg.F(srcFrom - pre), "-t", Ffmpeg.F(dur + pre + 0.1), "-i", src.Path]);
            string label = $"v{input}";
            RenderService.AppendVoiceChain(g, $"{input}:a:{v.StreamIndex}", v, pre, dur, fi, fo, Math.Max(0, seg.Start - from), label, bypass);
            labels.Add(label);
            input++;
        }
        if (labels.Count == 0) return null;
        if (labels.Count == 1) g.Append($"[{labels[0]}]anull[mix]");
        else g.Append(string.Concat(labels.Select(l => $"[{l}]"))).Append($"amix=inputs={labels.Count}:normalize=0:duration=longest[mix]");
        g.Append(";\n[mix]aformat=sample_fmts=s16:sample_rates=48000:channel_layouts=stereo[out]");
        scriptPath = Path.Combine(AppSettings.TempFolder, $"livevoice_{Guid.NewGuid():N}.txt");
        File.WriteAllText(scriptPath, g.ToString(), new UTF8Encoding(false));
        args.AddRange(Ffmpeg.FilterScriptArgs(scriptPath));
        args.AddRange(["-map", "[out]", "-f", "s16le", "-ar", "48000", "-ac", "2", "pipe:1"]);
        return args;
    }

    // ---------------- sound output (winmm waveOut) ----------------

    private void Run(Stream stream, double from, Func<double> clock)
    {
        var headers = new IntPtr[BufferCount];
        var data = new IntPtr[BufferCount];
        var chunk = new byte[BufferBytes];
        var written = new bool[BufferCount];
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        int flagsOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));
        IntPtr wave = IntPtr.Zero;
        try
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = Channels, nSamplesPerSec = Rate, wBitsPerSample = 16,
                nBlockAlign = BytesPerFrame, nAvgBytesPerSec = Rate * BytesPerFrame, cbSize = 0,
            };
            if (waveOutOpen(out wave, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, CALLBACK_NULL) != 0) return;
            waveOutPause(wave);
            lock (_lock) _wave = wave;

            for (int i = 0; i < BufferCount; i++)
            {
                data[i] = Marshal.AllocHGlobal(BufferBytes);
                headers[i] = Marshal.AllocHGlobal(hdrSize);
                Marshal.StructureToPtr(new WAVEHDR { lpData = data[i], dwBufferLength = BufferBytes }, headers[i], false);
                waveOutPrepareHeader(wave, headers[i], hdrSize);
            }

            bool Fill(int i)
            {
                int n = ReadFull(stream, chunk);
                if (n <= 0) return false;
                Marshal.Copy(chunk, 0, data[i], n);
                Marshal.WriteInt32(headers[i], (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwBufferLength)), n);
                written[i] = waveOutWrite(wave, headers[i], hdrSize) == 0;
                return true;
            }

            // pre-buffer, then start exactly when the picture reaches the start position
            bool eof = false;
            for (int i = 0; i < BufferCount && !eof && !_stop; i++) eof = !Fill(i);
            while (!_stop && clock() < from - 0.002) Thread.Sleep(2);
            if (_stop) return;
            waveOutRestart(wave);

            while (!_stop)
            {
                bool anyPending = false;
                for (int i = 0; i < BufferCount; i++)
                {
                    int flags = Marshal.ReadInt32(headers[i], flagsOffset);
                    if (written[i] && (flags & WHDR_DONE) == 0) { anyPending = true; continue; } // still playing
                    written[i] = false;
                    if (!eof)
                    {
                        Marshal.WriteInt32(headers[i], flagsOffset, flags & ~WHDR_DONE);
                        if (Fill(i)) anyPending = true; else eof = true;
                    }
                }
                if (eof && !anyPending) break;
                Thread.Sleep(8);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* stream ended / stopped */ }
        finally
        {
            // FFmpeg ended without delivering anything: a filter problem – report it instead of staying silent
            if (!_stop && _bytesRead == 0)
            {
                try { _process?.WaitForExit(1000); } catch { /* gone */ }
                string err;
                lock (_errors) err = _errors.ToString().Trim();
                var line = err.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
                              .FirstOrDefault(l => l.Contains("Error", StringComparison.OrdinalIgnoreCase) || l.Contains("Invalid", StringComparison.OrdinalIgnoreCase))
                           ?? err.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? L.T("FFmpeg delivered no sound.");
                Failed?.Invoke(line);
            }
            lock (_lock) _wave = IntPtr.Zero;
            if (wave != IntPtr.Zero)
            {
                waveOutReset(wave);
                for (int i = 0; i < BufferCount; i++)
                    if (headers[i] != IntPtr.Zero) waveOutUnprepareHeader(wave, headers[i], hdrSize);
                waveOutClose(wave);
            }
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] != IntPtr.Zero) Marshal.FreeHGlobal(headers[i]);
                if (data[i] != IntPtr.Zero) Marshal.FreeHGlobal(data[i]);
            }
        }
    }

    /// <summary>Reads until the buffer is full or the stream ends (whole frames only).</summary>
    private int ReadFull(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length && !_stop)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
            _bytesRead += n;
        }
        return total - total % BytesPerFrame;
    }

    // ---------------- winmm ----------------

    private const int WAVE_MAPPER = -1, CALLBACK_NULL = 0, WHDR_DONE = 1;
    private const uint TIME_BYTES = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public int dwBufferLength;
        public int dwBytesRecorded;
        public IntPtr dwUser;
        public int dwFlags;
        public int dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct MMTIME
    {
        [FieldOffset(0)] public uint wType;
        [FieldOffset(4)] public uint value;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hWaveOut, ref MMTIME pmmt, int cbmmt);
}
