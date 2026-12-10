using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace AF.ScreenRecorder.Services;

/// <summary>Which camera to record together with the screen.</summary>
/// <param name="Size">"1280x720" etc.; null / "Default" = the camera's own default format.</param>
public sealed record RecordingCamera(string Device, string? Size, int Fps);

/// <summary>The camera file of one recording segment and where it starts in screen time.</summary>
/// <param name="Offset">Camera time = screen time − Offset (the camera usually starts a fraction of a second later).</param>
public sealed record RecordedCamera(string Path, string Device, double Offset);

/// <summary>Lists the cameras (DirectShow video devices) through FFmpeg and grabs test pictures.</summary>
public static partial class CameraDevices
{
    // FFmpeg 5+:   [dshow @ 0000…] "Integrated Camera" (video)
    [GeneratedRegex("\"([^\"]+)\"\\s*\\((video|audio|none|audio, video|video, audio)\\)")]
    private static partial Regex TaggedRegex();

    // older FFmpeg: section headers "DirectShow video devices" / "DirectShow audio devices", then  "Name"
    [GeneratedRegex("^\\[dshow[^\\]]*\\]\\s+\"([^\"]+)\"\\s*$")]
    private static partial Regex PlainRegex();

    public static async Task<List<string>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<string>();
        if (!Ffmpeg.IsAvailable) return result;
        string err;
        try { err = await Ffmpeg.RunForStdErrAsync(["-hide_banner", "-nostdin", "-list_devices", "true", "-f", "dshow", "-i", "dummy"], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return result; }

        bool videoSection = false;
        foreach (var raw in err.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Contains("Alternative name", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains("DirectShow video devices", StringComparison.OrdinalIgnoreCase)) { videoSection = true; continue; }
            if (line.Contains("DirectShow audio devices", StringComparison.OrdinalIgnoreCase)) { videoSection = false; continue; }
            var m = TaggedRegex().Match(line);
            if (m.Success)
            {
                if (m.Groups[2].Value.Contains("video") && !result.Contains(m.Groups[1].Value)) result.Add(m.Groups[1].Value);
                continue;
            }
            var p = PlainRegex().Match(line);
            if (p.Success && videoSection && !result.Contains(p.Groups[1].Value)) result.Add(p.Groups[1].Value);
        }
        return result;
    }

    /// <summary>FFmpeg input arguments for a camera (DirectShow); without size / rate the camera's default is used.</summary>
    public static List<string> InputArgs(string device, string? size, int fps)
    {
        var args = new List<string> { "-thread_queue_size", "512", "-f", "dshow", "-rtbufsize", "512M" };
        if (!string.IsNullOrWhiteSpace(size) && size != "Default") args.AddRange(["-video_size", size]);
        if (fps > 0) args.AddRange(["-framerate", fps.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", "video=" + device]);
        return args;
    }

    /// <summary>One picture of the camera (for the "Test camera" button). Falls back to the default format.</summary>
    public static async Task<BitmapSource?> GrabTestFrameAsync(string device, string? size, int fps, CancellationToken ct = default)
    {
        foreach (var (sz, rate) in new[] { (size, fps), ((string?)null, 0) })
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error" };
            args.AddRange(InputArgs(device, sz, rate));
            // skip the first frames: many cameras need a moment for exposure / white balance
            args.AddRange(["-vf", "select=gte(n\\,10)", "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "-"]);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            byte[] bytes;
            try { bytes = await Ffmpeg.RunForBytesAsync(args, timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
            if (bytes.Length == 0) continue;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        return null;
    }
}

/// <summary>
/// Records the camera into its own file while the screen is recorded (a second FFmpeg process, so a camera problem never
/// endangers the screen recording). Its start in screen time is measured the same way as the start of the screen
/// recording: wall time since the process start minus the media time FFmpeg reports (smallest value = start-up delay).
/// </summary>
internal sealed class CameraRecorder
{
    private readonly RecordingCamera _camera;
    private readonly Stopwatch _clock;
    private readonly object _lock = new();
    private readonly StringBuilder _log = new();
    private Process? _process;
    private double _start, _firstFrameDelay = double.MaxValue;

    public CameraRecorder(RecordingCamera camera, Stopwatch clock)
    {
        _camera = camera;
        _clock = clock;
    }

    public string? Path { get; private set; }
    public bool IsRunning => _process is { HasExited: false };
    /// <summary>Clock time (seconds) of the first camera frame, or null if unknown.</summary>
    public double? FirstFrameTime
    {
        get { lock (_lock) return _firstFrameDelay < 10 ? _start + _firstFrameDelay : null; }
    }

    /// <summary>Starts the camera. Returns an error text if it could not be started (the screen recording goes on).</summary>
    public async Task<string?> StartAsync(string file)
    {
        string? lastError = null;
        // 1st try: the chosen format; 2nd try: the camera's default (not every camera supports every size / rate)
        foreach (var (size, fps) in new[] { (_camera.Size, _camera.Fps), ((string?)null, 0) })
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error" };
            args.AddRange(CameraDevices.InputArgs(_camera.Device, size, fps));
            args.AddRange(["-map", "0:v", "-an", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", "-pix_fmt", "yuv420p",
                           "-g", "30", "-progress", "pipe:1", "-stats_period", "0.25", "-y", file]);
            lock (_log) _log.Clear();
            var p = new Process { StartInfo = Ffmpeg.NewStartInfo(args) };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (_log) _log.AppendLine(e.Data); };
            p.OutputDataReceived += (_, e) => OnProgress(e.Data);
            lock (_lock)
            {
                _firstFrameDelay = double.MaxValue;
                _start = _clock.Elapsed.TotalSeconds;
            }
            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();

            // wait until the first frames are encoded (camera warmed up) – at most 4 s
            var until = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < until && !p.HasExited && FirstFrameTime == null) await Task.Delay(50);
            if (!p.HasExited)
            {
                _process = p;
                Path = file;
                return null;
            }
            lock (_log) lastError = _log.ToString().Trim();
            p.Dispose();
            try { File.Delete(file); } catch { /* nothing written */ }
            if (size == null && fps == 0) break;
        }
        return L.F("The camera \"{0}\" could not be started – the screen is recorded without it.", _camera.Device) +
               (string.IsNullOrEmpty(lastError) ? "" : "\n" + LastLine(lastError));
    }

    private static string LastLine(string text) => text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";

    private void OnProgress(string? line)
    {
        if (line == null || !line.StartsWith("out_time_us=")) return;
        if (!long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) || us <= 0) return;
        lock (_lock)
        {
            double candidate = _clock.Elapsed.TotalSeconds - _start - us / 1_000_000.0;
            if (candidate >= 0 && candidate < _firstFrameDelay) _firstFrameDelay = candidate;
        }
    }

    /// <summary>Ends the camera file gracefully.</summary>
    public async Task StopAsync()
    {
        var p = _process;
        if (p == null) return;
        _process = null;
        try
        {
            if (!p.HasExited)
            {
                await p.StandardInput.WriteAsync('q');
                await p.StandardInput.FlushAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await p.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException) { p.Kill(true); }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            try { p.Kill(true); } catch { /* already exited */ }
        }
        finally { p.Dispose(); }
    }
}
