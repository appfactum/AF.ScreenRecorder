using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Draws the animated mouse-click effect. The same drawing is used live in the preview and – rendered
/// to a short PNG sequence – by FFmpeg in the export, so both look identical.
///   Left click   : one expanding ring + soft dot
///   Double click : two rings in quick succession
///   Right click  : dashed ring
/// Each kind has its own color (project settings).
/// </summary>
public static class ClickEffectRenderer
{
    /// <summary>Length of one effect in seconds.</summary>
    public const double Duration = 0.7;

    /// <summary>Maximum ring radius in output pixels.</summary>
    public static double Radius(double outputHeight, double sizeFactor) => Math.Max(12, outputHeight * 0.032 * sizeFactor);

    /// <summary>Square bitmap size that fits the whole effect.</summary>
    public static int CanvasSize(double radius) => ((int)Math.Ceiling(radius * 2.6) + 2) & ~1;

    public static void Draw(DrawingContext dc, Point c, ClickKind kind, double progress, Color color, double radius)
    {
        double p = Math.Clamp(progress, 0, 1);
        double fade = 1 - p;

        // soft centre dot (shrinks slightly)
        var dot = new SolidColorBrush(Color.FromArgb((byte)(150 * fade), color.R, color.G, color.B));
        dot.Freeze();
        double dotR = radius * 0.34 * (1 - 0.35 * p);
        dc.DrawEllipse(dot, new Pen(new SolidColorBrush(Color.FromArgb((byte)(200 * fade), 255, 255, 255)), Math.Max(1, radius * 0.05)),
            c, dotR, dotR);

        DrawRing(dc, c, p, color, radius, dashed: kind == ClickKind.Right);
        if (kind == ClickKind.Double)
        {
            double p2 = (p - 0.28) / 0.72; // second ring follows the first
            if (p2 > 0) DrawRing(dc, c, p2, color, radius, dashed: false);
        }
    }

    private static void DrawRing(DrawingContext dc, Point c, double p, Color color, double radius, bool dashed)
    {
        double ease = 1 - Math.Pow(1 - p, 3);
        double r = radius * (0.35 + 0.65 * ease);
        double thickness = Math.Max(1.5, radius * 0.15 * (1 - 0.55 * p));
        byte a = (byte)(255 * (1 - p));

        // white halo keeps the ring visible on any background
        var halo = new Pen(new SolidColorBrush(Color.FromArgb((byte)(a * 0.55), 255, 255, 255)), thickness + Math.Max(1.5, radius * 0.06));
        var ring = new Pen(new SolidColorBrush(Color.FromArgb(a, color.R, color.G, color.B)), thickness);
        if (dashed)
        {
            var dash = new DashStyle(new double[] { 1.1, 0.9 }, 0);
            halo.DashStyle = dash;
            ring.DashStyle = dash;
        }
        dc.DrawEllipse(null, halo, c, r, r);
        dc.DrawEllipse(null, ring, c, r, r);
    }

    // ---------------------------------------------------------------- mapping

    /// <summary>Source pixel → output pixel (sources are scaled to fit and centred, like in the render).</summary>
    public static Point MapToOutput(Project p, MediaSource src, double x, double y)
    {
        double W = p.OutputWidth, H = p.OutputHeight;
        double sw = Math.Max(1, src.Width), sh = Math.Max(1, src.Height);
        double s = Math.Min(W / sw, H / sh);
        return new Point((W - sw * s) / 2 + x * s, (H - sh * s) / 2 + y * s);
    }

    /// <summary>One click effect placed on the output timeline.</summary>
    public readonly record struct PlacedClick(double Time, Point Position, ClickKind Kind);

    /// <summary>All click effects of the edited movie in output time / output pixels (follows cuts and reordering).</summary>
    /// <param name="applyZoom">Follow the zoom track (the effect sits where the click is in the zoomed picture).</param>
    /// <param name="ignoreSwitch">Also when click effects are switched off (used by "Auto zoom").</param>
    public static List<PlacedClick> PlaceAll(Project p, bool applyZoom = true, bool ignoreSwitch = false)
    {
        var result = new List<PlacedClick>();
        if (!p.ShowClicks && !ignoreSwitch) return result;
        foreach (var l in TimelineMath.Layout(p.VideoClips))
        {
            var src = p.FindSource(l.Clip.SourceId);
            if (src == null || l.Clip.IsBlack) continue;
            foreach (var c in src.Clicks)
                if (c.T >= l.Clip.In && c.T < l.Clip.Out)
                {
                    double t = l.Start + (c.T - l.Clip.In);
                    var pos = MapToOutput(p, src, c.X, c.Y);
                    if (applyZoom) pos = ZoomMath.At(p, t).Map(pos);
                    result.Add(new PlacedClick(t, pos, c.Kind));
                }
        }
        return result.OrderBy(c => c.Time).ToList();
    }

    /// <summary>Effects visible at output time t, with their animation progress (preview).</summary>
    public static IEnumerable<(PlacedClick Click, double Progress)> ActiveAt(Project p, double t)
    {
        if (!p.ShowClicks) yield break;
        foreach (var c in PlaceAll(p))
        {
            if (c.Time > t) yield break;
            if (t < c.Time + Duration) yield return (c, (t - c.Time) / Duration);
        }
    }

    // ---------------------------------------------------------------- export

    /// <summary>Renders the animation of one click kind to "prefix_000.png" … and returns the FFmpeg input pattern.</summary>
    public static string RenderSequence(string folder, ClickKind kind, Color color, double radius, int fps)
    {
        int size = CanvasSize(radius);
        int frames = (int)Math.Ceiling(Duration * fps) + 1;
        var center = new Point(size / 2.0, size / 2.0);
        string prefix = Path.Combine(folder, $"click_{kind.ToString().ToLowerInvariant()}_");
        for (int i = 0; i < frames; i++)
        {
            double progress = i / (double)fps / Duration;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) Draw(dc, center, kind, progress, color, radius);
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0)));
            using var fs = File.Create($"{prefix}{i:000}.png");
            enc.Save(fs);
        }
        return prefix + "%03d.png";
    }
}
