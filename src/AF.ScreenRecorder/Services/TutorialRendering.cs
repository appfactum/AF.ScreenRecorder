using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

// =====================================================================
//  Keyboard shortcut overlay
// =====================================================================

/// <summary>Draws the recorded shortcuts as key caps ("Ctrl" + "Shift" + "S") – identical in preview, snapshot and export.</summary>
public static class KeystrokeRenderer
{
    public readonly record struct PlacedKey(double Start, double End, string Text);

    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush CapFill = Freeze(new LinearGradientBrush(Color.FromArgb(240, 0x2B, 0x30, 0x3B), Color.FromArgb(240, 0x18, 0x1B, 0x22), 90));
    private static readonly Brush PanelFill = Freeze(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)));
    private static readonly Pen CapPen = FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1));

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    /// <summary>All shortcuts on the output timeline (follow cuts); repeated presses become "Ctrl + Z ×3".</summary>
    public static List<PlacedKey> PlaceAll(Project p)
    {
        var raw = new List<(double T, string Text)>();
        if (!p.ShowKeys) return new();
        foreach (var l in TimelineMath.Layout(p.VideoClips))
        {
            var src = p.FindSource(l.Clip.SourceId);
            if (src == null || l.Clip.IsBlack) continue;
            foreach (var k in src.Keys)
                if (k.T >= l.Clip.In && k.T < l.Clip.Out) raw.Add((l.Start + (k.T - l.Clip.In), k.Text));
        }
        raw.Sort((a, b) => a.T.CompareTo(b.T));
        var result = new List<PlacedKey>();
        int count = 1;
        foreach (var (t, text) in raw)
        {
            if (result.Count > 0)
            {
                var last = result[^1];
                string baseText = count > 1 ? last.Text[..last.Text.LastIndexOf(" ×", StringComparison.Ordinal)] : last.Text;
                if (baseText == text && t < last.End)
                {
                    count++;
                    result[^1] = new PlacedKey(last.Start, t + p.KeyDuration, $"{text} ×{count}");
                    continue;
                }
                if (t < last.End) result[^1] = last with { End = t }; // the new shortcut replaces the old one
            }
            count = 1;
            result.Add(new PlacedKey(t, t + p.KeyDuration, text));
        }
        return result;
    }

    /// <summary>Opacity at time t (short fade in / out).</summary>
    public static double Alpha(PlacedKey k, double t)
    {
        double a = Math.Clamp((t - k.Start) / 0.12, 0, 1);
        return Math.Min(a, Math.Clamp((k.End - t) / 0.2, 0, 1));
    }

    private sealed record Layout(Rect Panel, List<(Rect Cap, FormattedText Text)> Caps, List<(Point At, FormattedText Plus)> Pluses);

    private static Layout Measure(string text, Project p, double dip)
    {
        double W = Math.Max(64, p.OutputWidth), H = Math.Max(64, p.OutputHeight);
        double size = Math.Max(10, H * 0.032 * p.KeySize);
        double pad = size * 0.45, gap = size * 0.35;
        var parts = text.Split(" + ");
        var caps = new List<(Rect, FormattedText)>();
        var pluses = new List<(Point, FormattedText)>();
        double x = 0, capH = size * 1.75;
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                var plus = new FormattedText("+", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size * 0.9, Brushes.White, dip);
                pluses.Add((new Point(x + gap, (capH - plus.Height) / 2), plus));
                x += plus.Width + 2 * gap;
            }
            var ft = new FormattedText(parts[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, Brushes.White, dip);
            double w = Math.Max(capH, ft.WidthIncludingTrailingWhitespace + 2 * pad);
            caps.Add((new Rect(x, 0, w, capH), ft));
            x += w;
        }
        double margin = H * 0.05, panelPad = size * 0.4;
        double pw = x + 2 * panelPad, ph = capH + 2 * panelPad;
        double px = p.KeyPosition switch
        {
            KeyOverlayPosition.BottomLeft or KeyOverlayPosition.TopLeft => margin,
            KeyOverlayPosition.BottomRight or KeyOverlayPosition.TopRight => W - margin - pw,
            _ => (W - pw) / 2,
        };
        double py = p.KeyPosition is KeyOverlayPosition.TopCenter or KeyOverlayPosition.TopLeft or KeyOverlayPosition.TopRight
            ? margin : H - margin - ph;
        var panel = new Rect(Math.Round(px), Math.Round(py), pw, ph);
        var off = new Vector(panel.X + panelPad, panel.Y + panelPad);
        return new Layout(panel,
            caps.Select(c => (Rect.Offset(c.Item1, off), c.Item2)).ToList(),
            pluses.Select(pl => (pl.Item1 + off, pl.Item2)).ToList());
    }

    public static void Draw(DrawingContext dc, Project p, string text, double alpha, double dip = 1)
    {
        var l = Measure(text, p, dip);
        dc.PushOpacity(Math.Clamp(alpha, 0, 1));
        dc.DrawRoundedRectangle(PanelFill, null, l.Panel, l.Panel.Height * 0.22, l.Panel.Height * 0.22);
        foreach (var (cap, ft) in l.Caps)
        {
            dc.DrawRoundedRectangle(CapFill, CapPen, cap, cap.Height * 0.18, cap.Height * 0.18);
            dc.DrawText(ft, new Point(cap.X + (cap.Width - ft.Width) / 2, cap.Y + (cap.Height - ft.Height) / 2));
        }
        foreach (var (at, plus) in l.Pluses) dc.DrawText(plus, at);
        dc.Pop();
    }

    /// <summary>Renders one shortcut at the export scale; returns its top-left corner in export pixels.</summary>
    public static Point RenderToPng(Project p, string text, double scale, string path)
    {
        var l = Measure(text, p, 1);
        int x = (int)Math.Floor(l.Panel.X * scale), y = (int)Math.Floor(l.Panel.Y * scale);
        int w = Math.Max(2, (int)Math.Ceiling(l.Panel.Right * scale) - x), h = Math.Max(2, (int)Math.Ceiling(l.Panel.Bottom * scale) - y);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-x, -y));
            dc.PushTransform(new ScaleTransform(scale, scale));
            Draw(dc, p, text, 1);
            dc.Pop();
            dc.Pop();
        }
        PngTools.Save(dv, w, h, path);
        return new Point(x, y);
    }
}

// =====================================================================
//  Separately recorded cursor
// =====================================================================

/// <summary>Position, shape and visibility of a separately recorded cursor on the output timeline.</summary>
public static class CursorRenderer
{
    public readonly record struct CursorState(bool Visible, Point Tip, string ShapeKey, CursorShape? Shape, double Scale);

    private static readonly ConcurrentDictionary<string, CursorTrack?> Tracks = new();
    private static readonly ConcurrentDictionary<string, (double[] T, double[] X, double[] Y, int[] S)> Smoothed = new();
    private static readonly ConcurrentDictionary<string, BitmapSource> Images = new();

    public static CursorTrack? Load(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        return Tracks.GetOrAdd(path, f =>
        {
            try { return File.Exists(f) ? System.Text.Json.JsonSerializer.Deserialize<CursorTrack>(File.ReadAllText(f), Project.JsonOptions) : null; }
            catch { return null; }
        });
    }

    /// <summary>The cursor path resampled at 100 Hz and smoothed (centred moving average) – cached per file and strength.</summary>
    private static (double[] T, double[] X, double[] Y, int[] S)? Path100(string path, CursorTrack track, double smoothing)
    {
        string key = path + "|" + smoothing.ToString("0.00", CultureInfo.InvariantCulture);
        if (Smoothed.TryGetValue(key, out var cached)) return cached;
        var pts = track.Points;
        if (pts.Length == 0) return null;
        double end = pts[^1].T + 0.5;
        int n = (int)Math.Ceiling(end * 100) + 1;
        var t = new double[n]; var x = new double[n]; var y = new double[n]; var s = new int[n];
        int j = 0;
        for (int i = 0; i < n; i++)
        {
            double ti = i / 100.0;
            while (j + 1 < pts.Length && pts[j + 1].T <= ti) j++;
            var cur = pts[j];
            t[i] = ti;
            if (ti < pts[0].T) { x[i] = pts[0].X; y[i] = pts[0].Y; s[i] = pts[0].Shape; continue; }
            x[i] = cur.X; y[i] = cur.Y; s[i] = cur.Shape;
        }
        int win = (int)Math.Round(smoothing * 12); // up to ±0.12 s
        if (win > 0)
        {
            var sx = new double[n]; var sy = new double[n];
            double ax = 0, ay = 0;
            int lo = 0, hi = -1;
            for (int i = 0; i < n; i++)
            {
                int want = Math.Min(n - 1, i + win);
                while (hi < want) { hi++; ax += x[hi]; ay += y[hi]; }
                while (lo < i - win) { ax -= x[lo]; ay -= y[lo]; lo++; }
                int c = hi - lo + 1;
                sx[i] = ax / c; sy[i] = ay / c;
            }
            x = sx; y = sy;
        }
        var result = (t, x, y, s);
        Smoothed[key] = result;
        return result;
    }

    /// <summary>Source time of the last real movement before <paramref name="ts"/> (for "hide when idle").</summary>
    private static double LastMove(CursorTrack track, double ts)
    {
        var pts = track.Points;
        int lo = 0, hi = pts.Length - 1, idx = -1;
        while (lo <= hi) { int m = (lo + hi) / 2; if (pts[m].T <= ts) { idx = m; lo = m + 1; } else hi = m - 1; }
        for (int i = idx; i > 0; i--)
            if (Math.Abs(pts[i].X - pts[i - 1].X) + Math.Abs(pts[i].Y - pts[i - 1].Y) > 2 || pts[i].Shape != pts[i - 1].Shape) return pts[i].T;
        return 0;
    }

    /// <summary>The cursor at timeline time t (invisible if the clip has no separate cursor).</summary>
    public static CursorState At(Project p, double t, IList<VideoClipLayout>? layout = null)
    {
        layout ??= TimelineMath.Layout(p.VideoClips);
        var (clip, srcT) = TimelineMath.Locate(layout, t);
        if (clip == null || clip.Clip.IsBlack) return default;
        var src = p.FindSource(clip.Clip.SourceId);
        if (src is not { HasSeparateCursor: true } || Load(src.CursorPath) is not { } track) return default;
        var path = Path100(src.CursorPath!, track, p.CursorSmoothing);
        if (path is not { } pp) return default;
        int i = Math.Clamp((int)Math.Round(srcT * 100), 0, pp.T.Length - 1);
        int shapeId = pp.S[i];
        if (shapeId < 0 || shapeId >= track.Shapes.Count) return default;
        if (p.HideIdleCursor && srcT - LastMove(track, srcT) > p.CursorIdleSeconds) return default;
        var pos = ClickEffectRenderer.MapToOutput(p, src, pp.X[i], pp.Y[i]);
        pos = ZoomMath.At(p, t).Map(pos);
        double sourceScale = Math.Min(p.OutputWidth / Math.Max(1.0, src.Width), p.OutputHeight / Math.Max(1.0, src.Height));
        return new CursorState(true, pos, src.CursorPath + "#" + shapeId, track.Shapes[shapeId], p.CursorScale * sourceScale);
    }

    public static BitmapSource? Image(string key, CursorShape shape)
    {
        return Images.GetOrAdd(key, _ =>
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(Convert.FromBase64String(shape.Png));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        });
    }

    /// <summary>Preview / snapshot: draws the cursor at time t.</summary>
    public static void Draw(DrawingContext dc, Project p, double t)
    {
        var st = At(p, t);
        if (!st.Visible || st.Shape == null) return;
        var img = Image(st.ShapeKey, st.Shape);
        if (img == null) return;
        double s = st.Scale;
        var r = new Rect(st.Tip.X - st.Shape.HotX * s, st.Tip.Y - st.Shape.HotY * s, st.Shape.Width * s, st.Shape.Height * s);
        dc.DrawImage(img, r);
    }

    /// <summary>Export assets: one scaled PNG per cursor shape plus a sendcmd file that moves them frame by frame.</summary>
    public sealed record ExportAssets(IReadOnlyList<string> Pngs, string CommandFile);

    public static ExportAssets? BuildExport(Project p, double total, int fps, double outScale, string work)
    {
        if (!p.Sources.Any(s => s.HasSeparateCursor)) return null;
        var layout = TimelineMath.Layout(p.VideoClips);
        var keys = new List<string>();
        var imageKeys = new List<string>();
        var shapes = new List<CursorShape>();
        var scales = new List<double>();
        var cmd = new StringBuilder();
        int lastIndex = -1, lastX = int.MinValue, lastY = int.MinValue;
        int frames = (int)Math.Ceiling(total * fps);
        for (int f = 0; f <= frames; f++)
        {
            double t = f / (double)fps;
            var st = At(p, t, layout);
            int index = -1, x = 0, y = 0;
            if (st.Visible && st.Shape != null)
            {
                string key = st.ShapeKey + "@" + st.Scale.ToString("0.###", CultureInfo.InvariantCulture);
                index = keys.IndexOf(key);
                if (index < 0) { keys.Add(key); imageKeys.Add(st.ShapeKey); shapes.Add(st.Shape); scales.Add(st.Scale * outScale); index = keys.Count - 1; }
                double s = st.Scale * outScale;
                x = (int)Math.Round(st.Tip.X * outScale - st.Shape.HotX * s);
                y = (int)Math.Round(st.Tip.Y * outScale - st.Shape.HotY * s);
            }
            if (index == lastIndex && x == lastX && y == lastY) continue;
            var line = new StringBuilder(t.ToString("0.000", CultureInfo.InvariantCulture)).Append(' ');
            var parts = new List<string>();
            if (lastIndex >= 0 && lastIndex != index) parts.Add($"overlay@cur{lastIndex} x -4000, overlay@cur{lastIndex} y -4000");
            if (index >= 0) parts.Add($"overlay@cur{index} x {x}, overlay@cur{index} y {y}");
            if (parts.Count == 0) { lastIndex = index; continue; }
            cmd.Append(line).Append(string.Join(", ", parts)).Append(";\n");
            lastIndex = index; lastX = x; lastY = y;
        }
        if (keys.Count == 0) return null;
        var pngs = new List<string>();
        for (int k = 0; k < keys.Count; k++)
        {
            var img = Image(imageKeys[k], shapes[k]);
            var file = Path.Combine(work, $"cursor_{k}.png");
            int w = Math.Max(1, (int)Math.Round(shapes[k].Width * scales[k])), h = Math.Max(1, (int)Math.Round(shapes[k].Height * scales[k]));
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
            using (var dc = dv.RenderOpen()) dc.DrawImage(img, new Rect(0, 0, w, h));
            PngTools.Save(dv, w, h, file);
            pngs.Add(file);
        }
        var cmdFile = Path.Combine(work, "cursor.cmd");
        File.WriteAllText(cmdFile, cmd.ToString(), new UTF8Encoding(false));
        return new ExportAssets(pngs, cmdFile);
    }
}

// =====================================================================
//  Blur / pixelate, images, PNG helper
// =====================================================================

public static class CensorRenderer
{
    /// <summary>Blur radius / pixel size in output pixels.</summary>
    public static double BlockSize(double strength, double outputHeight) => Math.Max(3, outputHeight * 0.006 * strength);

    /// <summary>
    /// Draws the censored area from <paramref name="picture"/> (the frame below it): <paramref name="pictureRect"/> is where
    /// the picture lies in output pixels, <paramref name="area"/> the area to hide.
    /// </summary>
    public static void Draw(DrawingContext dc, BitmapSource? picture, Rect pictureRect, Rect area, bool pixelate, double strength, double outputHeight)
    {
        if (area.Width < 2 || area.Height < 2) return;
        if (picture == null || pictureRect.Width < 1)
        {
            // no picture available: frosted placeholder
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 0x80, 0x86, 0x90)), null, area);
            return;
        }
        double sx = picture.PixelWidth / pictureRect.Width, sy = picture.PixelHeight / pictureRect.Height;
        var src = new Int32Rect(
            (int)Math.Clamp(Math.Floor((area.X - pictureRect.X) * sx), 0, picture.PixelWidth - 1),
            (int)Math.Clamp(Math.Floor((area.Y - pictureRect.Y) * sy), 0, picture.PixelHeight - 1), 0, 0);
        src.Width = (int)Math.Clamp(Math.Ceiling(area.Width * sx), 1, picture.PixelWidth - src.X);
        src.Height = (int)Math.Clamp(Math.Ceiling(area.Height * sy), 1, picture.PixelHeight - src.Y);
        BitmapSource crop = new CroppedBitmap(picture, src);
        double block = BlockSize(strength, outputHeight) * (pixelate ? 1 : 1.6);
        double f = Math.Clamp(1 / (block * sx), 0.005, 1);
        var small = new TransformedBitmap(crop, new ScaleTransform(f, f));
        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, pixelate ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        using (var gc = group.Open()) gc.DrawImage(small, area);
        dc.PushClip(new RectangleGeometry(area));
        dc.DrawDrawing(group);
        dc.Pop();
    }
}

public static class PngTools
{
    private static readonly ConcurrentDictionary<string, BitmapSource?> Pictures = new();

    public static void Save(Visual visual, int w, int h, string path)
    {
        var rtb = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0)));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>A picture file, loaded once (null if missing or unreadable).</summary>
    public static BitmapSource? LoadPicture(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        return Pictures.GetOrAdd(path, f =>
        {
            try
            {
                if (!File.Exists(f)) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(f, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        });
    }
}
