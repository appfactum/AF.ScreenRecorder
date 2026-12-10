using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Draws a text box exactly the same way for the live preview and for the export
/// (export = this drawing rendered to a PNG and overlaid by FFmpeg), so the result is WYSIWYG.
/// The font size is chosen automatically: as large as possible while the text still fits.
/// </summary>
public static class TextBoxRenderer
{
    private static readonly Dictionary<(string, bool), Typeface> Faces = new();

    /// <summary>Font of a text box (cached); unknown fonts fall back to Segoe UI.</summary>
    private static Typeface FaceOf(TextClip clip)
    {
        var key = (clip.FontFamily ?? "Segoe UI", clip.Bold);
        lock (Faces)
        {
            if (!Faces.TryGetValue(key, out var face))
            {
                face = new Typeface(new FontFamily(key.Item1 + ", Segoe UI"), FontStyles.Normal, key.Item2 ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal);
                Faces[key] = face;
            }
            return face;
        }
    }
    private const double MinFontSize = 4;

    public static Color ParseColor(string? hex, Color fallback)
    {
        try { return hex is { Length: > 0 } ? (Color)ColorConverter.ConvertFromString(hex) : fallback; }
        catch { return fallback; }
    }

    /// <summary>Draws the box (background + text) with its top-left corner at (0,0).</summary>
    public static void Draw(DrawingContext dc, TextClip clip, double pixelsPerDip = 1.0)
    {
        double w = clip.Width, h = clip.Height;
        var bg = new SolidColorBrush(ParseColor(clip.Background, Colors.Black));
        bg.Freeze();
        double r = Math.Min(clip.CornerRadius, Math.Min(w, h) / 2);
        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), r, r);

        var ft = FitText(clip, pixelsPerDip);
        if (ft == null) return;

        double pad = EffectivePadding(clip);
        double innerH = h - 2 * pad;
        double y = clip.VAlign switch
        {
            TextVAlign.Top => pad,
            TextVAlign.Bottom => pad + innerH - ft.Height,
            _ => pad + (innerH - ft.Height) / 2,
        };
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        dc.DrawText(ft, new Point(pad, y));
        dc.Pop();
    }

    private static double EffectivePadding(TextClip clip) =>
        Math.Min(clip.Padding, Math.Min(clip.Width, clip.Height) / 3);

    /// <summary>Returns the formatted text at the largest font size that fits into the box.</summary>
    public static FormattedText? FitText(TextClip clip, double pixelsPerDip = 1.0)
    {
        var text = (clip.Text ?? "").Replace("\r\n", "\n").TrimEnd();
        if (text.Length == 0) return null;

        double pad = EffectivePadding(clip);
        double innerW = Math.Max(1, clip.Width - 2 * pad);
        double innerH = Math.Max(1, clip.Height - 2 * pad);
        var brush = new SolidColorBrush(ParseColor(clip.Foreground, Colors.White));
        brush.Freeze();
        var face = FaceOf(clip);
        var align = clip.HAlign switch
        {
            TextHAlign.Left => TextAlignment.Left,
            TextHAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Center,
        };

        // Words must never be broken in the middle: width scales linearly with font size,
        // so the widest word measured at 100 px gives an upper bound for the size.
        double widestWordAt100 = text
            .Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => Make(word, 100, brush, pixelsPerDip, face).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(1).Max();
        double upper = Math.Min(innerH * 1.2, widestWordAt100 > 0 ? innerW * 100 / widestWordAt100 * 0.995 : innerH);
        upper = Math.Max(MinFontSize, upper);

        FormattedText Build(double size)
        {
            var ft = Make(text, size, brush, pixelsPerDip, face);
            ft.MaxTextWidth = innerW;
            ft.TextAlignment = align;
            ft.Trimming = TextTrimming.None;
            return ft;
        }

        bool Fits(double size) => Build(size).Height <= innerH;

        double lo = MinFontSize, hi = upper;
        if (Fits(hi)) return Build(hi);
        for (int i = 0; i < 18 && hi - lo > 0.25; i++)
        {
            double mid = (lo + hi) / 2;
            if (Fits(mid)) lo = mid; else hi = mid;
        }
        return Build(lo);
    }

    private static FormattedText Make(string text, double size, Brush brush, double pixelsPerDip, Typeface face) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, pixelsPerDip);

    /// <summary>Renders the box to a transparent PNG in output pixels (used for the export).</summary>
    public static void RenderToPng(TextClip clip, string path)
    {
        int w = Math.Max(2, (int)Math.Round(clip.Width));
        int h = Math.Max(2, (int)Math.Round(clip.Height));
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) Draw(dc, clip);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0)));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
