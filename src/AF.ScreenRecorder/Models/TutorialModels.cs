using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace AF.ScreenRecorder.Models;

// =====================================================================
//  Zoom track (automatic zoom on clicks)
// =====================================================================

/// <summary>
/// A zoom on the zoom track: from <see cref="Start"/> the picture zooms smoothly to <see cref="Scale"/> around
/// <see cref="CenterX"/>/<see cref="CenterY"/> (output pixels), holds, and zooms back out before <see cref="End"/>.
/// Applies to the screen video only – camera, shapes, texts and keys stay where they are.
/// </summary>
public sealed class ZoomClip : ObservableObject
{
    private double _start, _duration = 3, _scale = 1.8, _cx = 960, _cy = 540, _ease = 0.6;
    private bool _isAuto;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double Start { get => _start; set { if (Set(ref _start, Math.Round(Math.Max(0, value), 3))) Raise(nameof(End)); } }
    public double Duration { get => _duration; set { if (Set(ref _duration, Math.Round(Math.Max(0.4, value), 3))) Raise(nameof(End)); } }
    [JsonIgnore] public double End => Start + Duration;
    /// <summary>Magnification while zoomed in (1.1 … 4).</summary>
    public double Scale { get => _scale; set => Set(ref _scale, Math.Round(Math.Clamp(value, 1.1, 4), 2)); }
    /// <summary>Point of the (unzoomed) video that is zoomed into, in output pixels.</summary>
    public double CenterX { get => _cx; set => Set(ref _cx, Math.Round(value)); }
    public double CenterY { get => _cy; set => Set(ref _cy, Math.Round(value)); }
    /// <summary>Length of the zoom-in and the zoom-out movement (seconds).</summary>
    public double Ease { get => _ease; set => Set(ref _ease, Math.Round(Math.Clamp(value, 0.1, 3), 2)); }
    /// <summary>Created by "Auto zoom" (replaced when it is run again).</summary>
    public bool IsAuto { get => _isAuto; set => Set(ref _isAuto, value); }

    public ZoomClip CloneWithNewId() => new()
    {
        Start = Start, Duration = Duration, Scale = Scale, CenterX = CenterX, CenterY = CenterY, Ease = Ease, IsAuto = false,
    };
}

/// <summary>The zoom state of the picture at a moment: magnification and the visible window.</summary>
public readonly record struct ZoomState(double Z, double OffsetX, double OffsetY)
{
    public static readonly ZoomState None = new(1, 0, 0);
    public bool IsZoomed => Z > 1.0005;
    /// <summary>Unzoomed video point → point in the zoomed picture.</summary>
    public Point Map(Point p) => new(p.X * Z - OffsetX, p.Y * Z - OffsetY);
    /// <summary>Point in the zoomed picture → unzoomed video point.</summary>
    public Point Unmap(Point q) => new((q.X + OffsetX) / Z, (q.Y + OffsetY) / Z);
    public Matrix Matrix => new(Z, 0, 0, Z, -OffsetX, -OffsetY);
}

public static class ZoomMath
{
    private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>0 … 1 zoom amount of a clip at time t (smooth in / out).</summary>
    public static double Amount(ZoomClip z, double t)
    {
        if (t < z.Start || t > z.End) return 0;
        double r = Math.Max(0.01, Math.Min(z.Ease, z.Duration / 2));
        double u = Math.Clamp(Math.Min((t - z.Start) / r, (z.End - t) / r), 0, 1);
        return u * u * (3 - 2 * u);
    }

    /// <summary>The zoom at timeline time t (identical to the FFmpeg expression of <see cref="Filter"/>).</summary>
    public static ZoomState At(Project p, double t)
    {
        double W = Math.Max(2, p.OutputWidth), H = Math.Max(2, p.OutputHeight);
        foreach (var z in p.ZoomClips)
        {
            if (t < z.Start || t > z.End) continue;
            double zz = 1 + (z.Scale - 1) * Amount(z, t);
            if (zz <= 1.0005) return ZoomState.None;
            double ox = Math.Clamp(z.CenterX * zz - W / 2, 0, W * zz - W);
            double oy = Math.Clamp(z.CenterY * zz - H / 2, 0, H * zz - H);
            return new ZoomState(zz, ox, oy);
        }
        return ZoomState.None;
    }

    /// <summary>
    /// FFmpeg filters (starting with ",") that zoom a stream whose time 0 is timeline time <paramref name="windowStart"/>:
    /// per-frame upscaling (scale eval=frame) and a moving crop back to the output size – smooth, sub-pixel exact.
    /// Empty when no zoom touches the window.
    /// </summary>
    public static string Filter(Project p, double windowStart, double windowDuration, int W, int H, double scale)
    {
        var zooms = p.ZoomClips.Where(z => z.End > windowStart && z.Start < windowStart + windowDuration).OrderBy(z => z.Start).ToList();
        if (zooms.Count == 0) return "";
        string T = $"(t+{F(windowStart)})";
        var zExpr = new StringBuilder();
        var cxExpr = new StringBuilder();
        var cyExpr = new StringBuilder();
        foreach (var z in zooms)
        {
            double r = Math.Max(0.01, Math.Min(z.Ease, z.Duration / 2));
            string u = $"clip(min(({T}-{F(z.Start)})/{F(r)},({F(z.End)}-{T})/{F(r)}),0,1)";
            zExpr.Append($"if(between({T},{F(z.Start)},{F(z.End)}),1+{F(z.Scale - 1)}*{u}*{u}*(3-2*{u}),");
            cxExpr.Append($"if(between({T},{F(z.Start)},{F(z.End)}),{F(z.CenterX * scale)},");
            cyExpr.Append($"if(between({T},{F(z.Start)},{F(z.End)}),{F(z.CenterY * scale)},");
        }
        zExpr.Append('1').Append(')', zooms.Count);
        cxExpr.Append(F(W / 2.0)).Append(')', zooms.Count);
        cyExpr.Append(F(H / 2.0)).Append(')', zooms.Count);
        return $",scale=w='trunc({W}*({zExpr})/2)*2':h='trunc({H}*({zExpr})/2)*2':eval=frame:flags=bicubic," +
               $"crop=w={W}:h={H}:x='clip(({cxExpr})*iw/{W}-{W / 2},0,iw-{W})':y='clip(({cyExpr})*ih/{H}-{H / 2},0,ih-{H})',setsar=1";
    }

    /// <summary>
    /// Creates zooms from the recorded clicks: clicks close in time and place form one zoom that starts shortly before
    /// the first click and ends a moment after the last one.
    /// </summary>
    public static List<ZoomClip> AutoZoom(Project p, double scale, double lead = 0.8, double hold = 1.6, double gap = 2.5)
    {
        var clicks = Services.ClickEffectRenderer.PlaceAll(p, applyZoom: false, ignoreSwitch: true);
        var result = new List<ZoomClip>();
        double W = Math.Max(2, p.OutputWidth), H = Math.Max(2, p.OutputHeight);
        double maxDist = Math.Min(W, H) * 0.35;
        int i = 0;
        while (i < clicks.Count)
        {
            var group = new List<Services.ClickEffectRenderer.PlacedClick> { clicks[i] };
            int j = i + 1;
            while (j < clicks.Count && clicks[j].Time - group[^1].Time < gap &&
                   (clicks[j].Position - Mean(group)).Length < maxDist)
                group.Add(clicks[j++]);
            var c = Mean(group);
            double start = Math.Max(0, group[0].Time - lead), end = group[^1].Time + hold;
            if (result.Count > 0 && start < result[^1].End + 0.3)
            {
                // too close to the previous zoom: let that one end where this one begins
                var prev = result[^1];
                double mid = (prev.End + start) / 2;
                prev.Duration = Math.Max(0.8, mid - 0.15 - prev.Start);
                start = Math.Max(prev.End + 0.3, start);
            }
            if (end - start >= 1)
                result.Add(new ZoomClip { Start = start, Duration = end - start, Scale = scale, CenterX = c.X, CenterY = c.Y, IsAuto = true });
            i = j;
        }
        return result;
    }

    private static Point Mean(List<Services.ClickEffectRenderer.PlacedClick> g) =>
        new(g.Average(x => x.Position.X), g.Average(x => x.Position.Y));
}

// =====================================================================
//  Keystrokes (shortcut overlay)
// =====================================================================

/// <summary>A keyboard shortcut pressed during a recording (time in the source file).</summary>
public sealed class KeyEvent
{
    public double T { get; set; }
    /// <summary>"Ctrl + Shift + S"</summary>
    public string Text { get; set; } = "";
}

public enum KeyOverlayPosition { BottomCenter, BottomLeft, BottomRight, TopCenter, TopLeft, TopRight }

// =====================================================================
//  Separately recorded mouse cursor
// =====================================================================

/// <summary>One cursor image (arrow, hand, I-beam …) with its hot spot.</summary>
public sealed class CursorShape
{
    public int Id { get; set; }
    public int HotX { get; set; }
    public int HotY { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>PNG, base64.</summary>
    public string Png { get; set; } = "";
}

/// <summary>Cursor position at a moment (source time, source pixels); Shape −1 = hidden.</summary>
public readonly record struct CursorSample(double T, int X, int Y, int Shape);

/// <summary>The cursor recording of one screen recording (sidecar file "*.cursor.json").</summary>
public sealed class CursorTrack
{
    public List<CursorShape> Shapes { get; set; } = new();
    /// <summary>Compact: [t, x, y, shape] per sample.</summary>
    public List<double[]> Samples { get; set; } = new();

    [JsonIgnore] private CursorSample[]? _cache;

    [JsonIgnore]
    public CursorSample[] Points => _cache ??= Samples.Where(s => s.Length >= 4)
        .Select(s => new CursorSample(s[0], (int)s[1], (int)s[2], (int)s[3])).OrderBy(s => s.T).ToArray();
}

// =====================================================================
//  Chapters
// =====================================================================

/// <summary>A chapter marker on the timeline (exported as MP4 chapters and as a YouTube chapter list).</summary>
public sealed class ChapterMarker : ObservableObject
{
    private double _time;
    private string _title = L.T("Chapter");

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double Time { get => _time; set => Set(ref _time, Math.Round(Math.Max(0, value), 3)); }
    public string Title { get => _title; set => Set(ref _title, string.IsNullOrWhiteSpace(value) ? L.T("Chapter") : value.Trim()); }
}

public static class ChapterMath
{
    public static string Stamp(double t)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(t)));
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    /// <summary>Chapters for the export: sorted, inside the video, the first one always at 0:00.</summary>
    public static List<(double Start, double End, string Title)> Chapters(Project p, double total)
    {
        var list = p.Markers.Where(m => m.Time < total - 0.5).OrderBy(m => m.Time).Select(m => (m.Time, m.Title)).ToList();
        if (list.Count == 0) return new();
        if (list[0].Time > 0.5) list.Insert(0, (0, L.T("Intro")));
        else list[0] = (0, list[0].Title);
        var result = new List<(double, double, string)>();
        for (int i = 0; i < list.Count; i++)
            result.Add((list[i].Time, i + 1 < list.Count ? list[i + 1].Time : total, list[i].Title));
        return result;
    }

    /// <summary>"00:00 Intro" lines for the YouTube description, plus hints when YouTube would not accept them.</summary>
    public static (string Text, string? Warning) YouTube(Project p, double total)
    {
        var ch = Chapters(p, total);
        var sb = new StringBuilder();
        foreach (var c in ch) sb.Append(Stamp(c.Start)).Append(' ').AppendLine(c.Title);
        string? warning = null;
        if (ch.Count is > 0 and < 3) warning = L.T("YouTube shows chapters only from 3 chapters on.");
        else if (ch.Any(c => c.End - c.Start < 10)) warning = L.T("YouTube needs every chapter to be at least 10 seconds long.");
        return (sb.ToString(), warning);
    }

    /// <summary>FFmpeg metadata file with the chapters (millisecond time base).</summary>
    public static string FfMetadata(Project p, double total)
    {
        var sb = new StringBuilder(";FFMETADATA1\n");
        foreach (var c in Chapters(p, total))
        {
            sb.Append("[CHAPTER]\nTIMEBASE=1/1000\n")
              .Append("START=").Append(((long)Math.Round(c.Start * 1000)).ToString(CultureInfo.InvariantCulture)).Append('\n')
              .Append("END=").Append(((long)Math.Round(c.End * 1000)).ToString(CultureInfo.InvariantCulture)).Append('\n')
              .Append("title=").Append(Escape(c.Title)).Append('\n');
        }
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("=", "\\=").Replace(";", "\\;").Replace("#", "\\#").Replace("\n", " ");
}

// =====================================================================
//  Brand kit
// =====================================================================

/// <summary>Colours, font, logo and presenter data used for intro, outro, lower thirds and the logo watermark.</summary>
public sealed class BrandKit
{
    public string Name { get; set; } = "My brand";
    public string PrimaryColor { get; set; } = "#FF1E2A44";
    public string AccentColor { get; set; } = "#FFFF4D5E";
    public string TextColor { get; set; } = "#FFFFFFFF";
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; } = true;
    public string? LogoPath { get; set; }
    public string PresenterName { get; set; } = "";
    public string PresenterRole { get; set; } = "";
    public string Website { get; set; } = "";
    public string IntroTitle { get; set; } = "";
    public string OutroTitle { get; set; } = L.T("Thanks for watching!");

    public BrandKit Clone() => System.Text.Json.JsonSerializer.Deserialize<BrandKit>(
        System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
}

// =====================================================================
//  Camera background
// =====================================================================

public enum CameraBackground { Original, Blur, Color, Remove }
