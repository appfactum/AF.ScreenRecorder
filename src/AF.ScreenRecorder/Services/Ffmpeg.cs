using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AF.ScreenRecorder.Services;

public sealed class FfmpegException(string message, string log) : Exception(message)
{
    public string Log { get; } = log;
}

/// <summary>Locates ffmpeg.exe and runs it.</summary>
public static partial class Ffmpeg
{
    private static string? _path;
    private static int _majorVersion = -1;

    public static string? Path => _path ??= Locate();
    public static bool IsAvailable => Path != null;

    /// <summary>Forces a new search (after the user has installed FFmpeg or picked a path).</summary>
    public static void Reset(string? explicitPath = null)
    {
        _path = explicitPath != null && File.Exists(explicitPath) ? explicitPath : null;
        _majorVersion = -1;
        _path ??= Locate();
    }

    private static string? Locate()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            AppSettings.Current.FfmpegPath ?? "",
            System.IO.Path.Combine(baseDir, "ffmpeg.exe"),
            System.IO.Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"),
            System.IO.Path.Combine(baseDir, "ffmpeg", "bin", "ffmpeg.exe"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
            @"C:\ffmpeg\bin\ffmpeg.exe",
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(System.IO.Path.Combine(dir.Trim('"'), "ffmpeg.exe")); } catch { /* invalid PATH entry */ }
        }
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));
    }

    /// <summary>Major version (e.g. 7). Unknown builds (git snapshots) are treated as new.</summary>
    public static int MajorVersion
    {
        get
        {
            if (_majorVersion >= 0) return _majorVersion;
            _majorVersion = 99;
            try
            {
                var psi = NewStartInfo(["-hide_banner", "-version"]);
                using var p = Process.Start(psi)!;
                var errTask = p.StandardError.ReadToEndAsync();
                var all = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                var first = all.Split('\n').FirstOrDefault() ?? "";
                var m = VersionRegex().Match(first);
                if (m.Success) _majorVersion = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            catch { /* keep default */ }
            return _majorVersion;
        }
    }

    [GeneratedRegex(@"version\s+n?(\d+)\.")]
    private static partial Regex VersionRegex();

    /// <summary>Arguments that load a filter graph from a file (syntax changed in FFmpeg 7).</summary>
    public static string[] FilterScriptArgs(string scriptPath)
        => MajorVersion >= 7 ? ["-/filter_complex", scriptPath] : ["-filter_complex_script", scriptPath];

    public static ProcessStartInfo NewStartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Path ?? throw new InvalidOperationException(L.T("FFmpeg was not found.")))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// Runs FFmpeg and reports progress (seconds of output written). Requires "-progress pipe:1" in args.
    /// Throws <see cref="FfmpegException"/> on failure and <see cref="OperationCanceledException"/> on cancel.
    /// </summary>
    public static async Task RunAsync(IEnumerable<string> args, Action<double>? progress = null, CancellationToken ct = default, string? workingDirectory = null)
    {
        var psi = NewStartInfo(args);
        if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var log = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) { log.AppendLine(e.Data); if (log.Length > 64_000) log.Remove(0, 16_000); } };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null || progress == null) return;
            // out_time_us / out_time_ms are both microseconds in FFmpeg
            if ((e.Data.StartsWith("out_time_us=") || e.Data.StartsWith("out_time_ms=")) &&
                long.TryParse(e.Data.AsSpan(e.Data.IndexOf('=') + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                progress(us / 1_000_000.0);
        };
        p.Start();
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* already gone */ }
            throw;
        }
        if (p.ExitCode != 0)
        {
            string text;
            lock (log) text = log.ToString();
            var lastLines = string.Join(Environment.NewLine, text.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(6));
            throw new FfmpegException(L.T("FFmpeg failed: ") + lastLines, text);
        }
    }

    /// <summary>Runs FFmpeg and returns everything it wrote to stdout (frames, PCM data …).</summary>
    public static async Task<byte[]> RunForBytesAsync(IEnumerable<string> args, CancellationToken ct = default)
    {
        var psi = NewStartInfo(args);
        using var p = new Process { StartInfo = psi };
        p.Start();
        var errTask = p.StandardError.ReadToEndAsync(ct);
        using var ms = new MemoryStream();
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* ignore */ }
            throw;
        }
        await errTask;
        return ms.ToArray();
    }

    /// <summary>Runs FFmpeg and returns stderr (FFmpeg prints media information there).</summary>
    public static async Task<string> RunForStdErrAsync(IEnumerable<string> args, CancellationToken ct = default)
    {
        var psi = NewStartInfo(args);
        using var p = new Process { StartInfo = psi };
        p.Start();
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var err = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        await outTask;
        return err;
    }

    public static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
