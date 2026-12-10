using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AF.ScreenRecorder.Services;

public sealed record MediaInfo(double Duration, int Width, int Height, bool HasVideo, bool HasAudio, int AudioStreamCount);

public static partial class MediaProbe
{
    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"Stream #\d+:\d+.*?: Video: .*?\b(\d{2,5})x(\d{2,5})\b")]
    private static partial Regex VideoRegex();

    [GeneratedRegex(@"Stream #\d+:\d+.*?: Audio: ")]
    private static partial Regex AudioRegex();

    [GeneratedRegex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex TimeRegex();

    /// <summary>Reads duration and size by parsing "ffmpeg -i" output (no ffprobe needed).</summary>
    public static async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        var err = await Ffmpeg.RunForStdErrAsync(["-hide_banner", "-nostdin", "-i", path], ct);
        double duration = 0;
        var d = DurationRegex().Match(err);
        if (d.Success) duration = ToSeconds(d);
        int w = 0, h = 0;
        var v = VideoRegex().Match(err);
        if (v.Success)
        {
            w = int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture);
            h = int.Parse(v.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        int audioCount = AudioRegex().Matches(err).Count;
        bool hasAudio = audioCount > 0;

        if (duration <= 0 && (v.Success || hasAudio))
        {
            // container without duration header: decode once and read the last timestamp
            var full = await Ffmpeg.RunForStdErrAsync(["-hide_banner", "-nostdin", "-i", path, "-f", "null", "-"], ct);
            var last = TimeRegex().Matches(full).LastOrDefault();
            if (last != null) duration = ToSeconds(last);
        }
        if (!v.Success && !hasAudio)
            throw new InvalidOperationException(L.F("\"{0}\" is not a supported media file.", Path.GetFileName(path)));
        return new MediaInfo(duration, w, h, v.Success, hasAudio, audioCount);
    }

    private static double ToSeconds(Match m) =>
        int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 +
        int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60 +
        double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
}

/// <summary>Small thumbnails along a video, used to draw the filmstrip on the timeline.</summary>
public sealed class Filmstrip(double step, IReadOnlyList<BitmapSource> frames, double aspect)
{
    public double Step { get; } = step;
    public IReadOnlyList<BitmapSource> Frames { get; } = frames;
    public double Aspect { get; } = aspect;

    public BitmapSource? FrameAt(double seconds)
    {
        if (Frames.Count == 0) return null;
        int i = (int)Math.Clamp(Math.Floor(seconds / Step), 0, Frames.Count - 1);
        return Frames[i];
    }
}

/// <summary>Peak values of an audio file, used to draw the waveform.</summary>
public sealed class Waveform(float[] peaks, int peaksPerSecond)
{
    public float[] Peaks { get; } = peaks;
    public int PeaksPerSecond { get; } = peaksPerSecond;

    public float PeakBetween(double from, double to)
    {
        int a = Math.Max(0, (int)(from * PeaksPerSecond));
        int b = Math.Min(Peaks.Length - 1, (int)Math.Ceiling(to * PeaksPerSecond));
        float max = 0;
        for (int i = a; i <= b; i++) max = Math.Max(max, Peaks[i]);
        return max;
    }
}

public static class MediaCache
{
    private const int ThumbHeight = 72;

    public static async Task<Filmstrip> CreateFilmstripAsync(string sourceId, string path, double duration, CancellationToken ct = default)
    {
        var dir = Path.Combine(AppSettings.CacheFolder, sourceId, "thumbs");
        double step = Math.Max(0.5, duration / 400.0);
        var marker = Path.Combine(dir, $"done_{step.ToString("0.###", CultureInfo.InvariantCulture)}.txt");
        if (!File.Exists(marker))
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            await Ffmpeg.RunAsync(
            [
                "-hide_banner", "-nostdin", "-loglevel", "error", "-i", path,
                "-vf", $"fps=1/{Ffmpeg.F(step)},scale=-2:{ThumbHeight}", "-q:v", "6",
                Path.Combine(dir, "t_%05d.jpg")
            ], null, ct);
            await File.WriteAllTextAsync(marker, "ok", ct);
        }

        return await Task.Run(() =>
        {
            var frames = new List<BitmapSource>();
            foreach (var f in Directory.GetFiles(dir, "t_*.jpg").OrderBy(f => f, StringComparer.Ordinal))
                frames.Add(LoadFrozen(f));
            double aspect = frames.Count > 0 ? frames[0].PixelWidth / (double)Math.Max(1, frames[0].PixelHeight) : 16 / 9.0;
            return new Filmstrip(step, frames, aspect);
        }, ct);
    }

    /// <param name="streams">Number of audio streams to mix (a recording can hold system audio + microphone).</param>
    /// <param name="streamIndices">Audio streams to include (mixed); null = the first audio stream.</param>
    public static async Task<Waveform> CreateWaveformAsync(string path, IReadOnlyList<int>? streamIndices = null, CancellationToken ct = default)
    {
        const int rate = 8000, peaksPerSecond = 50, samplesPerPeak = rate / peaksPerSecond;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", path };
        if (streamIndices is { Count: > 1 })
        {
            var inputs = string.Concat(streamIndices.Select(i => $"[0:a:{i}]"));
            args.AddRange(["-filter_complex", $"{inputs}amix=inputs={streamIndices.Count}:normalize=0[mix]", "-map", "[mix]"]);
        }
        else if (streamIndices is { Count: 1 })
            args.AddRange(["-map", $"0:a:{streamIndices[0]}"]);
        else args.Add("-vn");
        args.AddRange(["-ac", "1", "-ar", rate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "-"]);
        var pcm = await Ffmpeg.RunForBytesAsync(args, ct);
        int samples = pcm.Length / 2;
        var peaks = new float[Math.Max(1, (samples + samplesPerPeak - 1) / samplesPerPeak)];
        for (int i = 0; i < samples; i++)
        {
            short s = BitConverter.ToInt16(pcm, i * 2);
            float v = Math.Abs(s / 32768f);
            int p = i / samplesPerPeak;
            if (v > peaks[p]) peaks[p] = v;
        }
        // normalise so quiet music is still visible
        float max = peaks.Length > 0 ? peaks.Max() : 0;
        if (max > 0.01f) for (int i = 0; i < peaks.Length; i++) peaks[i] /= max;
        return new Waveform(peaks, peaksPerSecond);
    }

    public static BitmapSource LoadFrozen(string file)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(file);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}

/// <summary>Extracts single frames for the preview (with a small LRU cache).</summary>
public sealed class FrameGrabber
{
    private readonly ConcurrentDictionary<string, BitmapSource> _cache = new();
    private readonly LinkedList<string> _order = new();
    private const int CacheSize = 48;

    public async Task<BitmapSource?> GetFrameAsync(string path, double time, int maxWidth, CancellationToken ct)
    {
        var key = $"{path}|{Math.Round(time, 2).ToString(CultureInfo.InvariantCulture)}|{maxWidth}";
        if (_cache.TryGetValue(key, out var hit)) return hit;

        var bytes = await Ffmpeg.RunForBytesAsync(
        [
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-ss", Ffmpeg.F(Math.Max(0, time)), "-i", path,
            "-frames:v", "1", "-vf", $"scale='min(iw,{maxWidth})':-2",
            "-f", "image2pipe", "-vcodec", "bmp", "-"
        ], ct);
        if (bytes.Length == 0) return null;

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();

        lock (_order)
        {
            _cache[key] = bmp;
            _order.AddLast(key);
            while (_order.Count > CacheSize)
            {
                _cache.TryRemove(_order.First!.Value, out _);
                _order.RemoveFirst();
            }
        }
        return bmp;
    }

    public void Clear()
    {
        lock (_order) { _cache.Clear(); _order.Clear(); }
    }
}
