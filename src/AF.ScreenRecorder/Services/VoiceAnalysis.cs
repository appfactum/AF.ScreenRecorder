using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>Measurements for the automatic voice settings: background noise level and loudness (LUFS).</summary>
public static partial class VoiceAnalysis
{
    [GeneratedRegex(@"I:\s+(-?\d+(?:\.\d+)?)\s+LUFS")]
    private static partial Regex IntegratedRegex();

    /// <summary>The audible range of a voice clip in its source (the longest segment).</summary>
    private static (MediaSource Src, double From, double Duration)? Range(Project p, VoiceClip v)
    {
        var src = p.FindSource(v.SourceId);
        if (src == null || !File.Exists(src.Path)) return null;
        var seg = VoiceMath.Layout(p, TimelineMath.Layout(p.VideoClips)).Where(s => s.Voice == v).OrderByDescending(s => s.Duration).FirstOrDefault();
        double from = seg?.SrcIn ?? v.In, to = seg?.SrcOut ?? v.Out;
        return to - from < 0.3 ? null : (src, from, to - from);
    }

    /// <summary>
    /// Background noise and speech level of the clip in dBFS: RMS of 50 ms windows, the quiet 10 % = noise, the loud 10 % = speech.
    /// </summary>
    public static async Task<(double NoiseDb, double SpeechDb)?> MeasureNoiseAsync(Project p, VoiceClip v, CancellationToken ct = default)
    {
        if (Range(p, v) is not { } range) return null;
        var (src, from, dur) = range;
        var bytes = await Ffmpeg.RunForBytesAsync(
        [
            "-hide_banner", "-nostdin", "-loglevel", "error", "-ss", Ffmpeg.F(from), "-t", Ffmpeg.F(Math.Min(dur, 600)), "-i", src.Path,
            "-map", $"0:a:{v.StreamIndex}", "-vn", "-ac", "1", "-ar", "16000", "-af", "highpass=f=60", "-f", "f32le", "-",
        ], ct);
        int n = bytes.Length / 4;
        if (n < 1600) return null;
        var samples = new float[n];
        Buffer.BlockCopy(bytes, 0, samples, 0, n * 4);
        const int win = 800; // 50 ms
        var levels = new List<double>();
        for (int i = 0; i + win <= n; i += win)
        {
            double e = 0;
            for (int k = i; k < i + win; k++) e += samples[k] * (double)samples[k];
            levels.Add(10 * Math.Log10(e / win + 1e-12));
        }
        levels.Sort();
        double noise = levels[(int)(levels.Count * 0.10)];
        double speech = levels[Math.Min(levels.Count - 1, (int)(levels.Count * 0.90))];
        return (noise, speech);
    }

    /// <summary>Integrated loudness (LUFS) of the clip after the processing chain without output gain / limiter.</summary>
    public static async Task<double?> MeasureLoudnessAsync(Project p, VoiceClip v, VoiceEnhancement e, CancellationToken ct = default)
    {
        if (Range(p, v) is not { } range) return null;
        var (src, from, dur) = range;
        var chain = "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=mono";
        var fx = e.ToFilter(withOutput: false);
        if (fx.Length > 0) chain += "," + fx;
        if (Math.Abs(v.Volume - 1) > 0.001) chain += $",volume={Ffmpeg.F(v.Volume)}";
        chain += ",ebur128=framelog=quiet";
        var err = await Ffmpeg.RunForStdErrAsync(
        [
            "-hide_banner", "-nostdin", "-ss", Ffmpeg.F(from), "-t", Ffmpeg.F(dur), "-i", src.Path,
            "-map", $"0:a:{v.StreamIndex}", "-vn", "-af", chain, "-f", "null", "-",
        ], ct);
        var m = IntegratedRegex().Matches(err).LastOrDefault();
        if (m == null) return null;
        double lufs = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return lufs < -69 ? null : lufs; // silence
    }
}
