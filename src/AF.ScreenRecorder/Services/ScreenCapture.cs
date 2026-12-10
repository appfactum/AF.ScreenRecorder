using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services.Audio;

namespace AF.ScreenRecorder.Services;

/// <summary>What to record besides the picture.</summary>
/// <param name="MicSeparateTrack">Mark the microphone stream for the separate voice track in the editor.</param>
public sealed record RecordingAudio(bool SystemAudio, bool Microphone, string? MicrophoneDeviceId, bool MicSeparateTrack = false);

/// <summary>One recorded file (one per pause) and the audio streams it contains.</summary>
public sealed record RecordedSegment(string Path, IReadOnlyList<AudioStreamInfo> AudioStreams)
{
    /// <summary>The camera file recorded together with this segment, if any.</summary>
    public RecordedCamera? Camera { get; set; }
}

/// <summary>
/// Records a screen region with FFmpeg's gdigrab device. System audio (WASAPI loopback) and the
/// microphone (WASAPI capture) are fed live through named pipes into the same FFmpeg process,
/// so picture and sound end up synchronised in one .mkv (one audio stream per source).
/// Pausing ends the current segment; resuming starts a new one.
/// </summary>
public sealed class ScreenCapture : IAsyncDisposable
{
    private sealed record AudioInput(WasapiCapture Capture, AudioPipe Pipe, AudioStreamInfo Info);

    private readonly Int32Rect _region;
    private readonly int _fps;
    private readonly bool _cursor;
    private readonly RecordingAudio _audio;
    private readonly RecordingCamera? _camera;
    private CameraRecorder? _cameraRecorder;
    private readonly string _sessionName = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
    private readonly Stopwatch _elapsed = new();
    private readonly List<AudioInput> _inputs = new();
    private Process? _process;
    private StringBuilder _log = new();

    // ---- mouse clicks ----
    private readonly bool _recordClicks;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ClickTracker? _tracker;
    private readonly List<(double T, int X, int Y, bool Right)> _rawClicks = new();
    private readonly object _timingLock = new();
    private double _segmentStart;           // clock time when FFmpeg was started
    private double _firstFrameDelay;        // best estimate: FFmpeg start → first captured frame
    private const double DefaultFirstFrameDelay = 0.35;

    /// <summary>Window whose clicks are ignored (the recording control bar).</summary>
    public IntPtr ExcludedWindow { get; set; }

    // ---- keyboard shortcuts, chapter markers, separate cursor ----
    /// <summary>Record keyboard shortcuts for the key overlay (never ordinary typing).</summary>
    public bool RecordKeys { get; init; }
    /// <summary>Also record single special keys (Enter, Esc, Tab, F keys).</summary>
    public bool RecordSpecialKeys { get; init; } = true;
    /// <summary>Record the cursor separately (not in the video) so the editor can enlarge / smooth / hide it.</summary>
    public bool SeparateCursor { get; init; }
    private KeyTracker? _keyTracker;
    private CursorTracker? _cursorTracker;
    private readonly List<(double T, string Text)> _rawKeys = new();
    private readonly List<double> _rawMarkers = new();

    /// <summary>Sets a chapter marker at the current moment of the recording.</summary>
    public bool AddMarker()
    {
        if (!IsRecording) return false;
        lock (_timingLock) _rawMarkers.Add(_clock.Elapsed.TotalSeconds);
        return true;
    }

    private void OnShortcut(string text, double clockTime)
    {
        if (!IsRecording) return;
        lock (_timingLock) _rawKeys.Add((clockTime, text));
    }

    public ScreenCapture(Int32Rect physicalRegion, int fps, bool showCursor, RecordingAudio audio, bool recordClicks = true,
        RecordingCamera? camera = null)
    {
        _camera = camera;
        _recordClicks = recordClicks;
        // yuv420p / H.264 need even dimensions
        _region = new Int32Rect(physicalRegion.X, physicalRegion.Y, Math.Max(16, physicalRegion.Width & ~1), Math.Max(16, physicalRegion.Height & ~1));
        _fps = fps;
        _cursor = showCursor;
        _audio = audio;
    }

    public Int32Rect Region => _region;
    public List<RecordedSegment> Segments { get; } = new();
    /// <summary>Problems with audio devices (recording continues without that source).</summary>
    public List<string> Warnings { get; } = new();
    public bool IsRecording => _process is { HasExited: false };
    public TimeSpan Elapsed => _elapsed.Elapsed;

    public bool HasSystemAudio => _inputs.Any(i => !i.Info.IsMicrophone);
    public bool HasMicrophone => _inputs.Any(i => i.Info.IsMicrophone);
    /// <summary>True while the camera is recorded together with the screen.</summary>
    public bool HasCamera => _cameraRecorder?.IsRunning == true;
    /// <summary>Current peak levels 0 … 1 for the meters.</summary>
    public float SystemLevel => _inputs.FirstOrDefault(i => !i.Info.IsMicrophone)?.Capture.Level ?? 0;
    public float MicLevel => _inputs.FirstOrDefault(i => i.Info.IsMicrophone)?.Capture.Level ?? 0;

    public async Task StartSegmentAsync()
    {
        if (IsRecording) return;
        var file = Path.Combine(AppSettings.RecordingsFolder, $"rec_{_sessionName}_{Segments.Count + 1:00}.mkv");

        // ---- audio sources (opened first so FFmpeg can connect to their pipes) ----
        await OpenAudioAsync();

        // ---- camera: own FFmpeg process, started in parallel (it needs a moment to warm up) ----
        Task<string?>? cameraStart = null;
        if (_camera != null)
        {
            _cameraRecorder = new CameraRecorder(_camera, _clock);
            cameraStart = _cameraRecorder.StartAsync(Path.ChangeExtension(file, ".camera.mkv"));
        }

        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        foreach (var a in _inputs)
        {
            var f = a.Pipe.Format;
            args.AddRange([
                "-thread_queue_size", "4096", "-probesize", "32", "-analyzeduration", "0",
                "-f", f.FfmpegFormat,
                "-ar", f.SampleRate.ToString(CultureInfo.InvariantCulture),
                "-ac", f.Channels.ToString(CultureInfo.InvariantCulture),
                "-i", a.Pipe.PipePath,
            ]);
        }
        int videoInput = _inputs.Count;
        args.AddRange([
            "-thread_queue_size", "512", "-probesize", "32", "-analyzeduration", "0",
            "-f", "gdigrab",
            "-framerate", _fps.ToString(CultureInfo.InvariantCulture),
            "-draw_mouse", _cursor && !SeparateCursor ? "1" : "0",
            "-offset_x", _region.X.ToString(CultureInfo.InvariantCulture),
            "-offset_y", _region.Y.ToString(CultureInfo.InvariantCulture),
            "-video_size", $"{_region.Width}x{_region.Height}",
            "-i", "desktop",
            "-map", $"{videoInput}:v",
        ]);
        for (int i = 0; i < _inputs.Count; i++)
            args.AddRange(["-map", $"{i}:a", $"-metadata:s:a:{i}", $"title={_inputs[i].Info.Label}"]);
        // fast, near-lossless capture; keyframe every second keeps later cutting/seeking fast
        args.AddRange(["-c:v", "libx264", "-preset", "ultrafast", "-crf", "16", "-pix_fmt", "yuv420p",
                       "-g", _fps.ToString(CultureInfo.InvariantCulture)]);
        if (_inputs.Count > 0) args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        // progress reports let us measure when the first frame was really captured (click timing)
        args.AddRange(["-progress", "pipe:1", "-stats_period", "0.25", "-y", file]);

        _log = new StringBuilder();
        var p = new Process { StartInfo = Ffmpeg.NewStartInfo(args) };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_log) _log.AppendLine(e.Data); };
        p.OutputDataReceived += (_, e) => OnProgress(e.Data);
        lock (_timingLock)
        {
            _rawClicks.Clear();
            _rawKeys.Clear();
            _rawMarkers.Clear();
            _firstFrameDelay = double.MaxValue;
            _segmentStart = _clock.Elapsed.TotalSeconds;
        }
        if (RecordKeys && _keyTracker == null)
        {
            _keyTracker = new KeyTracker(_clock, RecordSpecialKeys);
            _keyTracker.Shortcut += OnShortcut;
        }
        if (SeparateCursor && _cursor) _cursorTracker = new CursorTracker(_clock, _region);
        if (_recordClicks && _tracker == null)
        {
            _tracker = new ClickTracker(_clock);
            _tracker.ButtonDown += OnButtonDown;
        }
        p.Start();
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        _process = p;

        // FFmpeg fails fast on invalid regions / missing codecs – detect that right away
        await Task.Delay(600);
        if (p.HasExited)
        {
            string log;
            lock (_log) log = _log.ToString();
            _process = null;
            p.Dispose();
            CloseAudio();
            if (cameraStart != null) { await cameraStart; await StopCameraAsync(); }
            throw new FfmpegException(L.T("The screen recording could not be started.\n") + log.Trim(), log);
        }
        Segments.Add(new RecordedSegment(file, _inputs.Select(i => i.Info).ToList()));
        Recovery.WriteJournal(Segments, _camera?.Device); // crash safety: the files being written right now
        if (cameraStart != null && await cameraStart is string cameraError)
        {
            if (!Warnings.Contains(cameraError)) Warnings.Add(cameraError);
            _cameraRecorder = null;
        }
        _elapsed.Start();
    }

    // ---------------- click recording ----------------

    private void OnProgress(string? line)
    {
        if (line == null || !line.StartsWith("out_time_us=")) return;
        if (!long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) || us <= 0) return;
        lock (_timingLock)
        {
            // wall time since start minus media time written so far → upper bound of the start-up delay;
            // the smallest value seen is the best estimate
            double candidate = _clock.Elapsed.TotalSeconds - _segmentStart - us / 1_000_000.0;
            if (candidate >= 0 && candidate < _firstFrameDelay) _firstFrameDelay = candidate;
        }
    }

    private void OnButtonDown(int x, int y, bool right, double clockTime)
    {
        if (!IsRecording) return; // paused or stopped
        if (x < _region.X || y < _region.Y || x >= _region.X + _region.Width || y >= _region.Y + _region.Height) return;
        if (ExcludedWindow != IntPtr.Zero && Native.NativeMethods.GetWindowRect(ExcludedWindow, out var bar) &&
            x >= bar.Left && x < bar.Right && y >= bar.Top && y < bar.Bottom) return;
        lock (_timingLock) _rawClicks.Add((clockTime, x - _region.X, y - _region.Y, right));
    }

    /// <summary>Converts the raw clicks of the finished segment to file time, detects double-clicks and saves them next to the video.</summary>
    private void SaveClicks(string videoFile)
    {
        List<(double T, int X, int Y, bool Right)> raw;
        double start, delay;
        lock (_timingLock)
        {
            raw = _rawClicks.OrderBy(c => c.T).ToList();
            start = _segmentStart;
            delay = _firstFrameDelay < 5 ? _firstFrameDelay : DefaultFirstFrameDelay;
        }
        if (!_recordClicks) return;

        double dblTime = ClickTracker.GetDoubleClickTime() / 1000.0;
        int dx = Math.Max(2, ClickTracker.GetSystemMetrics(ClickTracker.SM_CXDOUBLECLK) / 2);
        int dy = Math.Max(2, ClickTracker.GetSystemMetrics(ClickTracker.SM_CYDOUBLECLK) / 2);

        var clicks = new List<ClickEvent>();
        ClickEvent? lastLeft = null;
        double lastLeftRawT = 0;
        foreach (var c in raw)
        {
            double t = Math.Round(c.T - start - delay, 3);
            if (t < 0) continue;
            if (!c.Right && lastLeft is { Kind: ClickKind.Left } && c.T - lastLeftRawT <= dblTime &&
                Math.Abs(c.X - lastLeft.X) <= dx && Math.Abs(c.Y - lastLeft.Y) <= dy)
            {
                lastLeft.Kind = ClickKind.Double; // second press of a double-click → one double effect
                lastLeft = null;
                continue;
            }
            var ev = new ClickEvent { T = t, X = c.X, Y = c.Y, Kind = c.Right ? ClickKind.Right : ClickKind.Left };
            clicks.Add(ev);
            if (!c.Right) { lastLeft = ev; lastLeftRawT = c.T; }
        }
        try
        {
            File.WriteAllText(ClickSidecarPath(videoFile), System.Text.Json.JsonSerializer.Serialize(clicks, Project.JsonOptions));
        }
        catch { /* clicks are optional */ }
    }

    /// <summary>Keys and markers of the finished segment in file time ("*.meta.json"), the cursor track ("*.cursor.json").</summary>
    private void SaveMeta(string videoFile)
    {
        List<(double T, string Text)> keys;
        List<double> markers;
        double fileStart;
        lock (_timingLock)
        {
            keys = _rawKeys.ToList();
            markers = _rawMarkers.ToList();
            fileStart = _segmentStart + (_firstFrameDelay < 5 ? _firstFrameDelay : DefaultFirstFrameDelay);
        }
        try
        {
            var meta = new RecordingMeta
            {
                Keys = keys.Select(k => new KeyEvent { T = Math.Round(k.T - fileStart, 3), Text = k.Text }).Where(k => k.T >= 0).ToList(),
                Markers = markers.Select(m => Math.Round(Math.Max(0, m - fileStart), 3)).ToList(),
            };
            File.WriteAllText(MetaSidecarPath(videoFile), System.Text.Json.JsonSerializer.Serialize(meta, Project.JsonOptions));
        }
        catch { /* optional */ }
        var ct = _cursorTracker;
        _cursorTracker = null;
        if (ct != null)
        {
            try
            {
                var track = ct.Finish(fileStart);
                File.WriteAllText(CursorSidecarPath(videoFile), System.Text.Json.JsonSerializer.Serialize(track, Project.JsonOptions));
            }
            catch { /* optional */ }
            finally { ct.Dispose(); }
        }
    }

    public sealed class RecordingMeta
    {
        public List<KeyEvent> Keys { get; set; } = new();
        public List<double> Markers { get; set; } = new();
    }

    public static string MetaSidecarPath(string videoFile) => Path.ChangeExtension(videoFile, ".meta.json");
    public static string CursorSidecarPath(string videoFile) => Path.ChangeExtension(videoFile, ".cursor.json");

    public static RecordingMeta LoadMeta(string videoFile)
    {
        try
        {
            var f = MetaSidecarPath(videoFile);
            if (File.Exists(f)) return System.Text.Json.JsonSerializer.Deserialize<RecordingMeta>(File.ReadAllText(f), Project.JsonOptions) ?? new();
        }
        catch { /* ignore broken sidecar */ }
        return new();
    }

    /// <summary>"rec_x.mkv" → "rec_x.clicks.json"</summary>
    public static string ClickSidecarPath(string videoFile) => Path.ChangeExtension(videoFile, ".clicks.json");

    public static List<ClickEvent> LoadClicks(string videoFile)
    {
        try
        {
            var f = ClickSidecarPath(videoFile);
            if (File.Exists(f))
                return System.Text.Json.JsonSerializer.Deserialize<List<ClickEvent>>(File.ReadAllText(f), Project.JsonOptions) ?? new();
        }
        catch { /* ignore broken sidecar */ }
        return new();
    }

    private async Task OpenAudioAsync()
    {
        CloseAudio();
        if (_audio.SystemAudio) await TryOpenAsync(null, loopback: true, AudioStreamInfo.SystemAudio(), "System audio");
        if (_audio.Microphone)
        {
            var mic = AudioStreamInfo.Mic();
            mic.SeparateTrack = _audio.MicSeparateTrack;
            await TryOpenAsync(_audio.MicrophoneDeviceId, loopback: false, mic, "Microphone");
        }
    }

    private async Task TryOpenAsync(string? deviceId, bool loopback, AudioStreamInfo info, string what)
    {
        var cap = new WasapiCapture(deviceId, loopback);
        try
        {
            await cap.StartAsync();
            var pipe = new AudioPipe(cap, fillSilence: loopback);
            pipe.Open();
            if (!string.IsNullOrEmpty(cap.DeviceName)) info.Label = loopback ? "System audio" : $"Microphone ({cap.DeviceName})";
            _inputs.Add(new AudioInput(cap, pipe, info));
        }
        catch (Exception ex)
        {
            cap.Dispose();
            var msg = L.F("{0} is not recorded: {1}", what, ex.Message);
            if (!Warnings.Contains(msg)) Warnings.Add(msg);
        }
    }

    private void CloseAudio()
    {
        foreach (var a in _inputs)
        {
            a.Pipe.Dispose();
            a.Capture.Dispose();
        }
        _inputs.Clear();
    }

    /// <summary>Stops the current segment gracefully (the file is finalised by FFmpeg).</summary>
    public async Task StopSegmentAsync()
    {
        var p = _process;
        if (p == null) return;
        _process = null;
        _elapsed.Stop();
        try
        {
            if (!p.HasExited)
            {
                await p.StandardInput.WriteAsync('q');
                await p.StandardInput.FlushAsync();
                await Task.Delay(250);
                CloseAudio(); // ends the pipe inputs, so FFmpeg is not left waiting for audio
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await p.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { p.Kill(true); } // .mkv stays readable even then
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            try { p.Kill(true); } catch { /* already exited */ }
        }
        finally
        {
            CloseAudio();
            p.Dispose();
            if (Segments.Count > 0)
            {
                SaveClicks(Segments[^1].Path);
                SaveMeta(Segments[^1].Path);
            }
            await StopCameraAsync();
        }
    }

    /// <summary>Ends the camera file of the current segment and stores where it starts in screen time.</summary>
    private async Task StopCameraAsync()
    {
        var cam = _cameraRecorder;
        if (cam == null) return;
        _cameraRecorder = null;
        await cam.StopAsync();
        if (cam.Path == null || !File.Exists(cam.Path) || Segments.Count == 0 || _camera == null) return;
        double screenFirst, camFirst;
        lock (_timingLock) screenFirst = _segmentStart + (_firstFrameDelay < 5 ? _firstFrameDelay : DefaultFirstFrameDelay);
        camFirst = cam.FirstFrameTime ?? screenFirst;
        // camera time = screen time − offset: a camera that started 0.4 s after the screen has offset 0.4
        Segments[^1].Camera = new RecordedCamera(cam.Path, _camera.Device, Math.Round(camFirst - screenFirst, 3));
        Recovery.WriteJournal(Segments, _camera.Device);
    }

    /// <summary>Stops and deletes everything recorded in this session.</summary>
    public async Task DiscardAsync()
    {
        await StopSegmentAsync();
        CloseAudio();
        foreach (var s in Segments)
        {
            try { File.Delete(s.Path); } catch { /* ignore */ }
            try { File.Delete(ClickSidecarPath(s.Path)); } catch { /* ignore */ }
            try { File.Delete(MetaSidecarPath(s.Path)); } catch { /* ignore */ }
            try { File.Delete(CursorSidecarPath(s.Path)); } catch { /* ignore */ }
            if (s.Camera != null) try { File.Delete(s.Camera.Path); } catch { /* ignore */ }
        }
        StopClickTracking();
        Segments.Clear();
        Recovery.ClearJournal();
    }

    public void StopClickTracking()
    {
        _tracker?.Dispose();
        _tracker = null;
        _keyTracker?.Dispose();
        _keyTracker = null;
        _cursorTracker?.Dispose();
        _cursorTracker = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopSegmentAsync();
        CloseAudio();
        StopClickTracking();
    }
}
