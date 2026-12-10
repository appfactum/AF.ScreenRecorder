using System.Collections.ObjectModel;
using System.Globalization;

namespace AF.ScreenRecorder.Models;

/// <summary>A point of the music volume automation (timeline time → gain).</summary>
public sealed class VolumePoint : ObservableObject
{
    private double _time, _level = 1;

    /// <summary>Position on the output timeline in seconds.</summary>
    public double Time { get => _time; set => Set(ref _time, Math.Round(Math.Max(0, value), 3)); }
    /// <summary>Gain 0 … 2 (1 = 100 %, unchanged).</summary>
    public double Level { get => _level; set => Set(ref _level, Math.Round(Math.Clamp(value, 0, MaxLevel), 3)); }

    public const double MaxLevel = 2;
}

/// <summary>Evaluation and FFmpeg export of a volume automation curve (piecewise linear).</summary>
public static class VolumeAutomation
{
    public static List<VolumePoint> Sorted(IEnumerable<VolumePoint> points) => points.OrderBy(p => p.Time).ToList();

    /// <summary>Gain at time t. Before the first / after the last point the curve stays flat; no points = 1.</summary>
    public static double LevelAt(IList<VolumePoint> sorted, double t)
    {
        if (sorted.Count == 0) return 1;
        if (t <= sorted[0].Time) return sorted[0].Level;
        for (int i = 1; i < sorted.Count; i++)
        {
            var a = sorted[i - 1];
            var b = sorted[i];
            if (t < b.Time)
            {
                double span = b.Time - a.Time;
                return span <= 1e-6 ? b.Level : a.Level + (b.Level - a.Level) * (t - a.Time) / span;
            }
        }
        return sorted[^1].Level;
    }

    /// <summary>
    /// FFmpeg expression of the curve for <c>volume=eval=frame:volume='…'</c> (t = timeline time),
    /// or null if the automation does nothing (no points / all at 100 %).
    /// </summary>
    public static string? ToFfmpegExpression(IEnumerable<VolumePoint> points)
    {
        var p = Sorted(points);
        if (p.Count == 0 || p.All(x => Math.Abs(x.Level - 1) < 0.0005)) return null;
        static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

        // if(lt(t,t0), v0, if(lt(t,t1), v0 + (v1-v0)*(t-t0)/(t1-t0), … , vn))
        string expr = F(p[^1].Level);
        for (int i = p.Count - 1; i >= 1; i--)
        {
            var a = p[i - 1];
            var b = p[i];
            double span = Math.Max(0.001, b.Time - a.Time);
            string seg = $"{F(a.Level)}+({F(b.Level - a.Level)})*(t-{F(a.Time)})/{F(span)}";
            expr = $"if(lt(t,{F(b.Time)}),{seg},{expr})";
        }
        return $"if(lt(t,{F(p[0].Time)}),{F(p[0].Level)},{expr})";
    }
}
