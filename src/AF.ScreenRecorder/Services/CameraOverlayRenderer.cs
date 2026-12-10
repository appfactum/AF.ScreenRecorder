using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Geometry and drawing of the camera overlay (picture-in-picture). The preview, the PNG snapshot and the export use the
/// same calculations: which part of the camera picture is shown (aspect crop + zoom), the outline (rectangle, rounded,
/// circle) and the border. For the export the outline is rendered as an alpha mask PNG and the border as a PNG,
/// FFmpeg crops / scales / mirrors the camera video itself.
/// </summary>
public static class CameraOverlayRenderer
{
    private static readonly Brush PlaceholderFill = Freeze(new SolidColorBrush(Color.FromRgb(0x1B, 0x26, 0x2B)));
    private static readonly Brush PlaceholderIcon = Freeze(new SolidColorBrush(Color.FromArgb(160, 0x2E, 0xC4, 0xB6)));

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    /// <summary>Corner radius of the "Rounded" shape.</summary>
    public static double CornerRadius(double width, double height) => Math.Round(Math.Min(width, height) * 0.1);

    /// <summary>Outline of the overlay in the given rectangle.</summary>
    public static Geometry Outline(Rect r, CameraShape shape) => shape switch
    {
        CameraShape.Circle => new EllipseGeometry(r),
        CameraShape.Rounded => new RectangleGeometry(r, CornerRadius(r.Width, r.Height), CornerRadius(r.Width, r.Height)),
        _ => new RectangleGeometry(r),
    };

    /// <summary>
    /// Part of the camera picture that is shown, as fractions of the picture (0 … 1): the largest centred area with the
    /// overlay's aspect ratio, made smaller by the zoom factor.
    /// </summary>
    public static Rect CropFraction(double pictureAspect, double frameAspect, double zoom)
    {
        double fw = 1, fh = 1;
        if (pictureAspect > frameAspect) fw = frameAspect / pictureAspect; // picture wider → cut left / right
        else fh = pictureAspect / frameAspect;                             // picture taller → cut top / bottom
        zoom = Math.Max(1, zoom);
        fw /= zoom;
        fh /= zoom;
        return new Rect((1 - fw) / 2, (1 - fh) / 2, fw, fh);
    }

    /// <summary>
    /// Draws the overlay: the camera picture cropped into the outline (or a placeholder while no picture is loaded) and the
    /// border on top. <paramref name="opacity"/> is the fade state.
    /// </summary>
    public static void Draw(DrawingContext dc, CameraClip c, BitmapSource? picture, double opacity = 1, BitmapSource? personMask = null)
    {
        var r = c.Bounds;
        if (r.Width < 1 || r.Height < 1) return;
        bool masked = c.UsesMask && personMask != null && picture != null;
        bool cutOut = masked && c.Background == CameraBackground.Remove;
        dc.PushOpacity(Math.Clamp(opacity, 0, 1));
        if (!cutOut) dc.PushClip(Outline(r, c.Shape));
        else dc.PushClip(new RectangleGeometry(r));
        if (picture != null && picture.PixelWidth > 0 && picture.PixelHeight > 0)
        {
            double pw = picture.PixelWidth, ph = picture.PixelHeight;
            var crop = CropFraction(pw / ph, c.FrameAspect, c.Zoom);
            // scale the whole picture so that the cropped part exactly covers the overlay rectangle
            double sx = r.Width / (crop.Width * pw), sy = r.Height / (crop.Height * ph);
            var dest = new Rect(r.X - crop.X * pw * sx, r.Y - crop.Y * ph * sy, pw * sx, ph * sy);
            if (c.Mirror) dc.PushTransform(new ScaleTransform(-1, 1, r.X + r.Width / 2, 0));
            if (masked)
            {
                // background behind the person (AI mask: white = person)
                if (c.Background == CameraBackground.Blur)
                {
                    double f = Math.Clamp(1.0 / (1 + c.BackgroundBlur * 2.2), 0.02, 1);
                    var small = new TransformedBitmap(picture, new ScaleTransform(f, f));
                    var group = new DrawingGroup();
                    RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
                    using (var gc = group.Open()) gc.DrawImage(small, dest);
                    dc.DrawDrawing(group);
                }
                else if (c.Background == CameraBackground.Color)
                    dc.DrawRectangle(new SolidColorBrush(TextBoxRenderer.ParseColor(c.BackgroundColor, Colors.Black)), null, dest);
                var alpha = new ImageBrush(MaskToAlpha(personMask!)) { Viewport = dest, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
                dc.PushOpacityMask(alpha);
                dc.DrawImage(picture, dest);
                dc.Pop();
            }
            else dc.DrawImage(picture, dest);
            if (c.Mirror) dc.Pop();
        }
        else
        {
            dc.DrawRectangle(PlaceholderFill, null, r);
            // simple camera symbol in the middle
            double s = Math.Min(r.Width, r.Height) * 0.28;
            var cx = r.X + r.Width / 2;
            var cy = r.Y + r.Height / 2;
            dc.DrawRoundedRectangle(PlaceholderIcon, null, new Rect(cx - s * 0.75, cy - s * 0.45, s * 1.1, s * 0.9), s * 0.12, s * 0.12);
            var lens = new StreamGeometry();
            using (var g = lens.Open())
            {
                g.BeginFigure(new Point(cx + s * 0.4, cy - s * 0.1), true, true);
                g.LineTo(new Point(cx + s * 0.8, cy - s * 0.38), true, false);
                g.LineTo(new Point(cx + s * 0.8, cy + s * 0.38), true, false);
                g.LineTo(new Point(cx + s * 0.4, cy + s * 0.1), true, false);
            }
            dc.DrawGeometry(PlaceholderIcon, null, lens);
        }
        dc.Pop();
        if (!cutOut) DrawBorder(dc, r, c.Shape, c.BorderWidth, c.BorderColor);
        dc.Pop();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, BitmapSource> AlphaCache = new();

    /// <summary>Grey mask (white = person) → white picture with that transparency (for an opacity mask).</summary>
    public static BitmapSource MaskToAlpha(BitmapSource mask)
    {
        if (AlphaCache.TryGetValue(mask, out var cached)) return cached;
        var gray = new FormatConvertedBitmap(mask, PixelFormats.Gray8, null, 0);
        int w = gray.PixelWidth, h = gray.PixelHeight;
        var g8 = new byte[w * h];
        gray.CopyPixels(g8, w, 0);
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < g8.Length; i++)
        {
            byte a = g8[i];
            bgra[i * 4] = bgra[i * 4 + 1] = bgra[i * 4 + 2] = a; // premultiplied white
            bgra[i * 4 + 3] = a;
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, bgra, w * 4);
        result.Freeze();
        AlphaCache.AddOrUpdate(mask, result);
        return result;
    }

    /// <summary>The border lies inside the overlay rectangle (so the overlay never grows by its border).</summary>
    public static void DrawBorder(DrawingContext dc, Rect r, CameraShape shape, double width, string color)
    {
        if (width < 0.5) return;
        double half = width / 2;
        var inner = new Rect(r.X + half, r.Y + half, Math.Max(1, r.Width - width), Math.Max(1, r.Height - width));
        var pen = new Pen(new SolidColorBrush(TextBoxRenderer.ParseColor(color, Colors.White)), width);
        Geometry g = shape switch
        {
            CameraShape.Circle => new EllipseGeometry(inner),
            CameraShape.Rounded => new RectangleGeometry(inner, Math.Max(0, CornerRadius(r.Width, r.Height) - half),
                                                         Math.Max(0, CornerRadius(r.Width, r.Height) - half)),
            _ => new RectangleGeometry(inner),
        };
        dc.DrawGeometry(null, pen, g);
    }

    // ---------------- export assets ----------------

    /// <summary>White outline on black, <paramref name="w"/> × <paramref name="h"/> pixels: the alpha mask for FFmpeg's alphamerge.</summary>
    public static void RenderMaskPng(int w, int h, CameraShape shape, string path)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawGeometry(Brushes.White, null, Outline(new Rect(0, 0, w, h), shape));
        }
        Save(dv, w, h, path);
    }

    /// <summary>Only the border (transparent elsewhere), same size as the overlay.</summary>
    public static void RenderBorderPng(int w, int h, CameraShape shape, double width, string color, string path)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) DrawBorder(dc, new Rect(0, 0, w, h), shape, width, color);
        Save(dv, w, h, path);
    }

    private static void Save(DrawingVisual dv, int w, int h, string path)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0)));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
