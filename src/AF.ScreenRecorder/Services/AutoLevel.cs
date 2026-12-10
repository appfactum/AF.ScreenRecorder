using System.IO;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>Parameters of the automatic music levelling (defaults = what the editor uses).</summary>
public sealed record AutoLevelSettings
{
    /// <summary>Wanted music loudness relative to the voice (0 dB = about the same loudness).</summary>
    public double OffsetDb { get; init; } = 0;
    /// <summary>The voice must differ by more than this from the current music level to cause a change …</summary>
    public double ThresholdDb { get; init; } = 3;
    /// <summary>… for longer than this (seconds of speech; pauses do not count).</summary>
    public double HoldSeconds { get; init; } = 3;
    /// <summary>Window of the short-term loudness measurement (seconds).</summary>
    public double LevelWindowSeconds { get; init; } = 1;
    /// <summary>Length of the smooth fade from the old to the new music level.</summary>
    public double RampSeconds { get; init; } = 1.5;
    /// <summary>Limits of the correction (+6 dB = 200 %, the maximum of the automation).</summary>
    public double MinDb { get; init; } = -30;
    public double MaxDb { get; init; } = 6;
    /// <summary>
    /// Pause detection: parts more than <see cref="SpeechRangeDb"/> below the loud parts of the voice (95th percentile)
    /// count as pauses and are ignored – but never louder than this absolute floor.
    /// </summary>
    public double SpeechGateDb { get; init; } = -60;
    public double SpeechRangeDb { get; init; } = 25;
    /// <summary>Resolution of the analysis in seconds.</summary>
    public double BinSeconds { get; init; } = 0.1;
}

/// <summary>
/// Creates the music volume automation from the loudness of the voice track: where the voice gets clearly louder or
/// quieter for more than a few seconds, the music follows with a soft ramp, so both end up at nearly the same loudness.
///
/// 1. Both tracks are decoded (mono, 8 kHz, high-pass 100 Hz so bass does not dominate) and measured as energy per bin
///    on the output timeline, including the clip volumes.
/// 2. Short-term loudness = median level (dB) of the 0.1 s bins in a sliding 1 s window; voice pauses are left out,
///    so speaking pauses do not pull the music down. The median reacts the same to louder and quieter parts, so a
///    change has to last about as long on the timeline as it is measured.
/// 3. Wanted correction = voice loudness − music loudness. The music level only changes when the wanted correction
///    stays more than <see cref="AutoLevelSettings.ThresholdDb"/> away from the current level for longer than
///    <see cref="AutoLevelSettings.HoldSeconds"/> (hysteresis); short peaks or quiet words change nothing.
/// 4. Each change becomes two automation points: old level → new level over <see cref="AutoLevelSettings.RampSeconds"/>.
/// Where there is no speech or no music, the last level is kept.
/// </summary>
public static class AutoLevel
{
    private const int SampleRate = 8000;

    /// <summary>Analyses the project and returns the new automation points (time, level 0 … 2).</summary>
    public static async Task<List<(double Time, double Level)>> AnalyseAsync(Project project, AutoLevelSettings s, CancellationToken ct = default)
    {
        var layout = TimelineMath.Layout(project.VideoClips);
        double total = TimelineMath.ContentEnd(project);
        if (total <= 0) return new();
        int n = (int)Math.Ceiling(total / s.BinSeconds) + 1;
        var voice = new double[n];
        var music = new double[n];

        // ---- voice track: exactly the parts that are heard (cut, moved, volume) ----
        foreach (var seg in VoiceMath.Layout(project, layout))
        {
            var src = project.FindSource(seg.Voice.SourceId);
            if (src == null || !File.Exists(src.Path) || seg.Voice.Volume <= 0.001) continue;
            var samples = await DecodeAsync(src.Path, seg.Voice.StreamIndex, seg.SrcIn, seg.Duration, ct);
            Accumulate(voice, samples, seg.Start, seg.Voice.Volume, s.BinSeconds);
        }
        // ---- music track: every clip with its own volume (the automation itself is what we compute) ----
        foreach (var a in project.AudioClips.Where(a => a.Start < total))
        {
            var src = project.FindSource(a.SourceId);
            if (src == null || !File.Exists(src.Path) || a.Volume <= 0.001) continue;
            var samples = await DecodeAsync(src.Path, 0, a.In, Math.Min(a.Duration, total - a.Start), ct);
            Accumulate(music, samples, a.Start, a.Volume, s.BinSeconds);
        }
        ct.ThrowIfCancellationRequested();
        return Compute(voice, music, s);
    }

    /// <summary>Mono float samples of one audio stream (high-passed, 8 kHz).</summary>
    private static async Task<float[]> DecodeAsync(string path, int streamIndex, double from, double duration, CancellationToken ct)
    {
        if (duration <= 0.01) return [];
        var bytes = await Ffmpeg.RunForBytesAsync(
        [
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-ss", Ffmpeg.F(from), "-t", Ffmpeg.F(duration), "-i", path,
            "-map", $"0:a:{streamIndex}", "-vn", "-ac", "1", "-ar", SampleRate.ToString(),
            "-af", "highpass=f=100", "-f", "f32le", "-",
        ], ct);
        var samples = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
        return samples;
    }

    /// <summary>Adds the mean square of the samples (× volume²) to the bins of the timeline.</summary>
    private static void Accumulate(double[] bins, float[] samples, double start, double volume, double binSeconds)
    {
        double perBin = SampleRate * binSeconds, g = volume * volume;
        for (int i = 0; i < samples.Length; i++)
        {
            int b = (int)((start + (double)i / SampleRate) / binSeconds);
            if (b < 0 || b >= bins.Length) continue;
            double x = samples[i];
            bins[b] += x * x * g / perBin;
        }
    }

    private static double Db(double energy) => energy > 1e-12 ? 10 * Math.Log10(energy) : -120;

    /// <summary>
    /// The levelling itself (pure function, independent of FFmpeg): energies per bin → automation points.
    /// Returns an empty list if voice and music never sound at the same time.
    /// </summary>
    public static List<(double Time, double Level)> Compute(double[] voice, double[] music, AutoLevelSettings s)
    {
        int n = Math.Min(voice.Length, music.Length);
        int w = Math.Max(1, (int)Math.Round(s.HoldSeconds / s.BinSeconds));        // bins a change must last
        int lw = Math.Max(1, (int)Math.Round(s.LevelWindowSeconds / s.BinSeconds)); // loudness window
        int half = lw / 2;

        // ---- pause detection relative to the loud parts of this voice (works for quiet and loud microphones) ----
        var voiceDb = new double[n];
        var musicDb = new double[n];
        for (int i = 0; i < n; i++) { voiceDb[i] = Db(voice[i]); musicDb[i] = Db(music[i]); }
        var levels = voice.Take(n).Where(e => e > 1e-12).Select(Db).OrderBy(x => x).ToList();
        double gate = s.SpeechGateDb;
        if (levels.Count > 0) gate = Math.Max(gate, levels[Math.Min(levels.Count - 1, (int)(levels.Count * 0.95))] - s.SpeechRangeDb);

        // ---- short-term loudness of both tracks (median dB in the window, pauses left out) ----
        var wanted = new double[n];
        var vs = new List<double>(lw + 1);
        var ms = new List<double>(lw + 1);
        for (int i = 0; i < n; i++)
        {
            vs.Clear();
            ms.Clear();
            for (int j = Math.Max(0, i - half); j <= Math.Min(n - 1, i + half); j++)
            {
                if (voiceDb[j] > gate) vs.Add(voiceDb[j]);
                if (musicDb[j] > -60) ms.Add(musicDb[j]);
            }
            // enough speech (a quarter of the window) and music (half of it) for a reliable value
            if (vs.Count < Math.Max(1, lw / 4) || ms.Count < Math.Max(1, lw / 2)) { wanted[i] = double.NaN; continue; }
            double d = Median(vs) - Median(ms) + s.OffsetDb;
            wanted[i] = Math.Clamp(d, s.MinDb, s.MaxDb);
        }

        // ---- start level: median of the first measured seconds ----
        int first = Array.FindIndex(wanted, v => !double.IsNaN(v));
        if (first < 0) return new();
        var startValues = wanted.Skip(first).Where(v => !double.IsNaN(v)).Take(w).ToList();
        double cur = Quantise(Median(startValues));
        var points = new List<(double Time, double Db)> { (0, cur) };

        // ---- hysteresis: change only after the voice stays clearly louder / quieter for HoldSeconds ----
        int runStart = -1, runSign = 0;
        var run = new List<double>();
        for (int i = first; i < n; i++)
        {
            double d = wanted[i];
            if (double.IsNaN(d)) continue; // pause / no music: keep the level, the running check just waits
            double diff = d - cur;
            int sign = diff > s.ThresholdDb ? 1 : diff < -s.ThresholdDb ? -1 : 0;
            if (sign == 0 || sign != runSign)
            {
                runStart = sign == 0 ? -1 : i;
                runSign = sign;
                run.Clear();
                if (sign == 0) continue;
            }
            run.Add(d);
            if (run.Count < w) continue;

            // lasting change: the new level is the median of the deviating part, faded in softly from where it began
            double next = Quantise(Median(run));
            double t0 = Math.Max(runStart * s.BinSeconds, points[^1].Time);
            points.Add((t0, cur));
            points.Add((t0 + s.RampSeconds, next));
            cur = next;
            runStart = -1;
            runSign = 0;
            run.Clear();
        }

        // ---- dB → level, drop points that change nothing ----
        var result = new List<(double Time, double Level)>();
        foreach (var (t, db) in points)
        {
            double level = Math.Clamp(Math.Pow(10, db / 20), 0, VolumePoint.MaxLevel);
            level = Math.Round(level, 3);
            if (result.Count >= 2 && Math.Abs(result[^1].Level - level) < 0.0005 && Math.Abs(result[^2].Level - level) < 0.0005)
                result[^1] = (Math.Round(t, 3), level);
            else
                result.Add((Math.Round(t, 3), level));
        }
        return result;
    }

    /// <summary>Half-dB steps: avoids tiny meaningless differences between the levels.</summary>
    private static double Quantise(double db) => Math.Round(db * 2) / 2;

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var v = values.OrderBy(x => x).ToList();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
