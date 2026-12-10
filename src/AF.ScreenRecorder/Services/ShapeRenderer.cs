using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Draws shapes in output-video pixels. The preview draws with it directly; the export renders each shape
/// to a tightly cropped transparent PNG (at the export resolution) that FFmpeg overlays – so both look identical.
/// </summary>
public static class ShapeRenderer
{
    // ---------------------------------------------------------------- drawing

    public static void Draw(DrawingContext dc, ShapeClip s, double videoWidth, double videoHeight)
    {
        var stroke = TextBoxRenderer.ParseColor(s.StrokeColor, Colors.Red);
        var fill = TextBoxRenderer.ParseColor(s.FillColor, Color.FromArgb(0x40, 0xFF, 0x3B, 0x4E));
        double t = s.StrokeThickness;
        var p1 = new Point(s.X1, s.Y1);
        var p2 = new Point(s.X2, s.Y2);
        var box = new Rect(p1, p2);

        if (s.IsImage)
        {
            // picture fitted into the box (aspect ratio kept), with its own opacity
            var pic = PngTools.LoadPicture(s.ImagePath);
            dc.PushOpacity(s.Opacity);
            if (pic != null && pic.PixelWidth > 0 && pic.PixelHeight > 0)
            {
                double k = Math.Min(box.Width / pic.PixelWidth, box.Height / pic.PixelHeight);
                double w = pic.PixelWidth * k, h = pic.PixelHeight * k;
                dc.DrawImage(pic, new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h));
            }
            else
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, 0x80, 0x86, 0x90)), new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, box);
            }
            dc.Pop();
            return;
        }
        if (s.IsCensor)
        {
            // the real effect is computed from the video below (preview, snapshot, export) – this is only the outline
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0x80, 0x86, 0x90)), null, box);
            return;
        }

        if (s.IsSpotlight)
        {
            // darkened frame with a hole – no shadow, the dimming is the effect
            var hole = HoleGeometry(s, box);
            var dim = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, videoWidth, videoHeight)), hole);
            dc.DrawGeometry(Brush(fill), null, dim);
            if (t > 0) dc.DrawGeometry(null, MakePen(stroke, t, s.LineStyle), hole);
            return;
        }

        var parts = BuildParts(s, box, p1, p2);
        if (s.Shadow)
        {
            // soft shadow without blur: two offset layers – keeps the figure readable on any screen content
            double off = Math.Max(1.5, Math.Max(t, 2) * 0.45);
            // a translucent fill casts only a faint shadow
            byte fillShadow(byte a) => (byte)Math.Min(a, fill.A / 3);
            DrawParts(dc, parts, Color.FromArgb(55, 0, 0, 0), Color.FromArgb(fillShadow(55), 0, 0, 0), t, s.LineStyle, new Vector(off * 1.6, off * 1.6));
            DrawParts(dc, parts, Color.FromArgb(70, 0, 0, 0), Color.FromArgb(fillShadow(70), 0, 0, 0), t, s.LineStyle, new Vector(off * 0.8, off * 0.8));
        }
        DrawParts(dc, parts, stroke, fill, t, s.LineStyle, default);
    }

    /// <summary>The figure split into stroked outline, optional fill and solid (filled) arrow heads.</summary>
    private sealed record Parts(Geometry? Outline, Geometry? Fill, Geometry? Heads);

    private static Parts BuildParts(ShapeClip s, Rect box, Point p1, Point p2)
    {
        switch (s.Kind)
        {
            case ShapeKind.Ellipse:
            {
                var g = new EllipseGeometry(box);
                return new Parts(g, s.IsFilled ? g : null, null);
            }
            case ShapeKind.Line:
                return new Parts(new LineGeometry(p1, p2), null, null);
            case ShapeKind.Arrow:
            case ShapeKind.DoubleArrow:
                return ArrowParts(p1, p2, s.StrokeThickness, s.Kind == ShapeKind.DoubleArrow);
            default: // Rectangle
            {
                double r = Math.Min(s.CornerRadius, Math.Min(box.Width, box.Height) / 2);
                var g = new RectangleGeometry(box, r, r);
                return new Parts(g, s.IsFilled ? g : null, null);
            }
        }
    }

    public static double ArrowHeadLength(double thickness) => Math.Max(12, Math.Max(thickness, 1) * 3.6);

    private static Parts ArrowParts(Point p1, Point p2, double thickness, bool both)
    {
        var v = p2 - p1;
        double len = v.Length;
        if (len < 1) return new Parts(new LineGeometry(p1, p2), null, null);
        v /= len;
        var n = new Vector(-v.Y, v.X);
        double head = Math.Min(ArrowHeadLength(thickness), len * (both ? 0.45 : 0.8));
        double half = head * 0.5;

        Geometry Tip(Point tip, Vector dir)
        {
            var baseC = tip - dir * head;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(tip, true, true);
                c.LineTo(baseC + n * half, true, true);
                c.LineTo(baseC + dir * head * 0.18, true, true); // slight notch looks less clumsy
                c.LineTo(baseC - n * half, true, true);
            }
            return g;
        }

        // the shaft ends inside the head, so no line end pokes out at the tip
        var shaftStart = both ? p1 + v * head * 0.7 : p1;
        var shaftEnd = p2 - v * head * 0.7;
        var heads = new GeometryGroup();
        heads.Children.Add(Tip(p2, v));
        if (both) heads.Children.Add(Tip(p1, -v));
        return new Parts(new LineGeometry(shaftStart, shaftEnd), null, heads);
    }

    private static void DrawParts(DrawingContext dc, Parts parts, Color stroke, Color fill, double thickness, ShapeLineStyle style, Vector offset)
    {
        if (offset != default) dc.PushTransform(new TranslateTransform(offset.X, offset.Y));
        if (parts.Fill != null && fill.A > 0) dc.DrawGeometry(Brush(fill), null, parts.Fill);
        if (parts.Outline != null && thickness > 0) dc.DrawGeometry(null, MakePen(stroke, thickness, style), parts.Outline);
        if (parts.Heads != null)
            dc.DrawGeometry(Brush(stroke), new Pen(Brush(stroke), Math.Max(1, thickness * 0.35)) { LineJoin = PenLineJoin.Round }, parts.Heads);
        if (offset != default) dc.Pop();
    }

    private static Geometry HoleGeometry(ShapeClip s, Rect box)
    {
        if (s.Kind == ShapeKind.SpotlightEllipse) return new EllipseGeometry(box);
        double r = Math.Min(s.CornerRadius, Math.Min(box.Width, box.Height) / 2);
        return new RectangleGeometry(box, r, r);
    }

    private static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Pen MakePen(Color color, double thickness, ShapeLineStyle style)
    {
        var pen = new Pen(Brush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
            DashCap = PenLineCap.Round,
        };
        // dash lengths are multiples of the thickness; round caps add half a thickness at each dash end
        pen.DashStyle = style switch
        {
            ShapeLineStyle.Dashed => new DashStyle(new[] { 2.0, 2.4 }, 0),
            ShapeLineStyle.Dotted => new DashStyle(new[] { 0.0, 2.0 }, 0),
            _ => DashStyles.Solid,
        };
        pen.Freeze();
        return pen;
    }

    // ---------------------------------------------------------------- geometry helpers

    /// <summary>Area that the figure can paint (incl. stroke, arrow heads, shadow) in video pixels.</summary>
    public static Rect Bounds(ShapeClip s, double videoWidth, double videoHeight)
    {
        if (s.IsSpotlight) return new Rect(0, 0, videoWidth, videoHeight);
        var r = new Rect(new Point(s.X1, s.Y1), new Point(s.X2, s.Y2));
        double t = s.StrokeThickness;
        double margin = t + (s.Kind is ShapeKind.Arrow or ShapeKind.DoubleArrow ? ArrowHeadLength(t) : 0) + (s.Shadow ? Math.Max(t, 2) + 4 : 0) + 4;
        r.Inflate(margin, margin);
        r.Intersect(new Rect(0, 0, videoWidth, videoHeight));
        return r.IsEmpty ? new Rect(0, 0, 2, 2) : r;
    }

    /// <summary>Hit test in video pixels. <paramref name="tolerance"/> = extra pick distance (screen-independent).</summary>
    public static bool HitTest(ShapeClip s, Point p, double tolerance, bool selected)
    {
        var a = new Point(s.X1, s.Y1);
        var b = new Point(s.X2, s.Y2);
        if (s.IsLine)
            return DistanceToSegment(p, a, b) <= s.StrokeThickness / 2 + tolerance;

        var box = new Rect(a, b);
        var outer = box; outer.Inflate(s.StrokeThickness / 2 + tolerance, s.StrokeThickness / 2 + tolerance);
        if (!outer.Contains(p)) return false;
        // filled figures, spotlight holes and the selected figure react on their whole area,
        // outlined figures only near their border – so they don't block what is inside them
        if (s.IsFilled || s.IsSpotlight || selected) return true;
        var inner = box; inner.Inflate(-(s.StrokeThickness / 2 + tolerance), -(s.StrokeThickness / 2 + tolerance));
        if (inner.Width <= 0 || inner.Height <= 0) return true;
        if (s.Kind == ShapeKind.Ellipse)
        {
            // distance from the ellipse outline, normalised
            double rx = box.Width / 2, ry = box.Height / 2;
            if (rx < 1 || ry < 1) return true;
            var c = new Point(box.X + rx, box.Y + ry);
            double k = Math.Sqrt(Math.Pow((p.X - c.X) / rx, 2) + Math.Pow((p.Y - c.Y) / ry, 2));
            double band = (s.StrokeThickness / 2 + tolerance) / Math.Min(rx, ry);
            return Math.Abs(k - 1) <= band;
        }
        return !inner.Contains(p);
    }

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double l2 = ab.LengthSquared;
        if (l2 < 1e-9) return (p - a).Length;
        double t = Math.Clamp(Vector.Multiply(p - a, ab) / l2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    // ---------------------------------------------------------------- export

    /// <summary>
    /// Renders the shape at <paramref name="scale"/> (export size / project size) into a cropped PNG.
    /// Returns the top-left position (export pixels) where FFmpeg has to overlay it.
    /// </summary>
    public static Point RenderToPng(ShapeClip s, double videoWidth, double videoHeight, double scale, string path)
    {
        var bounds = Bounds(s, videoWidth, videoHeight);
        int x = (int)Math.Floor(bounds.X * scale), y = (int)Math.Floor(bounds.Y * scale);
        int w = Math.Max(2, (int)Math.Ceiling(bounds.Right * scale) - x);
        int h = Math.Max(2, (int)Math.Ceiling(bounds.Bottom * scale) - y);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-x, -y));
            dc.PushTransform(new ScaleTransform(scale, scale));
            Draw(dc, s, videoWidth, videoHeight);
            dc.Pop();
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0)));
        using var fs = File.Create(path);
        enc.Save(fs);
        return new Point(x, y);
    }
}
