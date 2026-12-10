using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Controls;

/// <summary>
/// Overlay layer of the preview, sized in output-video pixels (it lives inside a Viewbox).
/// Draws the camera overlay, shapes, click effects and text boxes that are visible at <see cref="Time"/> with the same
/// renderers as the export, lets the user select / move / resize them directly and draw new shapes.
/// Stacking order (bottom → top): video, camera, shapes, click effects, text boxes – identical to the export.
/// </summary>
public sealed class PreviewCanvas : FrameworkElement
{
    private static readonly Pen SelPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4F, 0x8C, 0xFF)), 2));
    private static readonly Pen SelDashPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4F, 0x8C, 0xFF)), 1.5) { DashStyle = DashStyles.Dash });
    private static readonly Pen GuidePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0xB8)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen HoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1) { DashStyle = DashStyles.Dot });
    private const double HandleScreenSize = 10;
    private const double SnapScreenPixels = 8;
    private const double PickScreenPixels = 6;

    private static Pen Freeze(Pen p) { p.Freeze(); return p; }

    public static readonly DependencyProperty ProjectProperty = DependencyProperty.Register(nameof(Project), typeof(Project), typeof(PreviewCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TimeProperty = DependencyProperty.Register(nameof(Time), typeof(double), typeof(PreviewCanvas),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(PreviewCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public Project? Project { get => (Project?)GetValue(ProjectProperty); set => SetValue(ProjectProperty, value); }
    public double Time { get => (double)GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }

    /// <summary>Current pictures of the camera clips at <see cref="Time"/> (loaded by the editor; missing = placeholder).</summary>
    private Dictionary<CameraClip, (BitmapSource? Picture, BitmapSource? Mask)> _cameraPictures = new();

    public void SetCameraPictures(Dictionary<CameraClip, (BitmapSource? Picture, BitmapSource? Mask)> pictures)
    {
        _cameraPictures = pictures;
        InvalidateVisual();
    }

    // ---- the screen frame below (for blur / pixelate) and the zoom it is shown with ----
    private BitmapSource? _baseFrame;
    private Rect _baseRect;
    private ZoomState _zoom = ZoomState.None;
    private Brush? _colorFill;

    /// <summary>The frame shown below the canvas: where it lies (unzoomed, output pixels), its zoom, or the colour of a colour clip.</summary>
    public void SetBase(BitmapSource? frame, Rect rect, ZoomState zoom, Brush? colorFill)
    {
        _baseFrame = frame;
        _baseRect = rect;
        _zoom = zoom;
        _colorFill = colorFill;
        InvalidateVisual();
    }

    private (BitmapSource? Picture, BitmapSource? Mask) CameraPicture(CameraClip c) =>
        _cameraPictures.TryGetValue(c, out var v) ? v : (null, null);

    /// <summary>Visible part of the video while a zoom is selected (unzoomed output pixels).</summary>
    private Rect ZoomWindow(ZoomClip z)
    {
        double W = Project?.OutputWidth > 0 ? Project.OutputWidth : ActualWidth, H = Project?.OutputHeight > 0 ? Project.OutputHeight : ActualHeight;
        double w = W / z.Scale, h = H / z.Scale;
        return new Rect(Math.Clamp(z.CenterX - w / 2, 0, W - w), Math.Clamp(z.CenterY - h / 2, 0, H - h), w, h);
    }

    /// <summary>Raised on double-click on a text box (the editor focuses the text field).</summary>
    public event EventHandler<TextClip>? EditTextRequested;
    /// <summary>Raised when the user has finished drawing a new shape (geometry set, not yet in the project).</summary>
    public event EventHandler<ShapeClip>? ShapeDrawn;
    /// <summary>Raised when draw mode starts or ends.</summary>
    public event EventHandler? DrawModeChanged;
    /// <summary>Creates the styled draft for a new shape (the editor applies the remembered look).</summary>
    public Func<ShapeKind, ShapeClip>? DraftFactory { get; set; }

    /// <summary>Kind of shape being drawn, or null when not in draw mode.</summary>
    public ShapeKind? DrawKind { get; private set; }

    private enum Op { None, Move, Resize, Endpoint, Draw }
    private Op _op;
    private int _handle;
    private Point _down;
    private Rect _startRect;
    private Point _startP1, _startP2;
    private object? _active;
    private object? _hover;
    private ShapeClip? _draft;
    private double? _guideX, _guideY;

    public PreviewCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    // =====================================================================
    //  Draw mode
    // =====================================================================

    public void BeginDraw(ShapeKind kind)
    {
        End();
        DrawKind = kind;
        _hover = null;
        Cursor = Cursors.Cross;
        Focus();
        DrawModeChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void CancelDraw()
    {
        if (DrawKind == null) return;
        DrawKind = null;
        _draft = null;
        End();
        Cursor = null;
        DrawModeChanged?.Invoke(this, EventArgs.Empty);
    }

    // =====================================================================
    //  Helpers
    // =====================================================================

    /// <summary>How many screen pixels one video pixel currently occupies (the Viewbox scale).</summary>
    private double ScreenScale
    {
        get
        {
            var root = PresentationSource.FromVisual(this)?.RootVisual as Visual;
            if (root == null || ActualWidth <= 0) return 1;
            try { return Math.Max(0.01, TransformToAncestor(root).TransformBounds(new Rect(0, 0, 100, 100)).Width / 100); }
            catch (InvalidOperationException) { return 1; }
        }
    }

    public IEnumerable<TextClip> VisibleTexts() =>
        Project?.TextClips.Where(t => Time >= t.Start && Time < t.End) ?? Enumerable.Empty<TextClip>();

    public IEnumerable<ShapeClip> VisibleShapes() =>
        Project?.ShapeClips.Where(s => Time >= s.Start && Time < s.End) ?? Enumerable.Empty<ShapeClip>();

    /// <summary>Camera overlays shown at <see cref="Time"/> (not hidden, track not muted) with their fade state.</summary>
    public IEnumerable<(CameraClip Camera, double Alpha)> VisibleCameras()
    {
        var p = Project;
        if (p == null || p.CameraClips.Count == 0) yield break;
        foreach (var v in CameraMath.Visible(p, TimelineMath.Layout(p.VideoClips)))
            if (Time >= v.Start && Time < v.End) yield return (v.Camera, v.AlphaAt(Time));
    }

    /// <summary>True if the camera clip covers <see cref="Time"/> – also when it is hidden or muted (it can still be placed).</summary>
    private bool CameraAtTime(CameraClip c)
    {
        var p = Project;
        if (p == null) return false;
        return CameraMath.Layout(p, TimelineMath.Layout(p.VideoClips)).Any(s => s.Camera == c && Time >= s.Start && Time < s.End);
    }

    private bool IsVisible(object? item) => item switch
    {
        TextClip t => Time >= t.Start && Time < t.End,
        ShapeClip s => Time >= s.Start && Time < s.End,
        CameraClip c => CameraAtTime(c),
        ZoomClip z => z == SelectedItem,
        _ => false,
    };

    /// <summary>Redraws when properties of the selected/visible items change.</summary>
    public void Refresh() => InvalidateVisual();

    private static Rect RectOf(TextClip t) => new(t.X, t.Y, t.Width, t.Height);
    private static Rect BoxOf(ShapeClip s) => new(new Point(s.X1, s.Y1), new Point(s.X2, s.Y2));

    private Rect RectOfItem(object item) => item switch
    {
        TextClip t => RectOf(t),
        ShapeClip s => BoxOf(s),
        CameraClip c => c.Bounds,
        ZoomClip z => ZoomWindow(z),
        _ => Rect.Empty,
    };

    private static double FadeAlpha(double time, double start, double duration, double fadeIn, double fadeOut)
    {
        double local = time - start;
        double fi = Math.Min(fadeIn, duration / 2), fo = Math.Min(fadeOut, duration / 2);
        double alpha = 1;
        if (fi > 0 && local < fi) alpha = local / fi;
        if (fo > 0 && duration - local < fo) alpha = Math.Min(alpha, (duration - local) / fo);
        return Math.Clamp(alpha, 0, 1);
    }

    private static Pen ScaledPen(Pen p, double scale)
    {
        var copy = p.Clone();
        copy.Thickness = p.Thickness / scale;
        copy.Freeze();
        return copy;
    }

    // =====================================================================
    //  Rendering
    // =====================================================================

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        double s = ScreenScale;
        var proj = Project;
        double W = proj?.OutputWidth > 0 ? proj.OutputWidth : ActualWidth;
        double H = proj?.OutputHeight > 0 ? proj.OutputHeight : ActualHeight;

        if (_colorFill != null) dc.DrawRectangle(_colorFill, null, new Rect(0, 0, W, H)); // colour clip

        // 0) camera overlay (picture-in-picture) directly on the screen video
        var shownCameras = VisibleCameras().ToList();
        foreach (var (cam, alpha) in shownCameras)
        {
            var (pic, mask) = CameraPicture(cam);
            CameraOverlayRenderer.Draw(dc, cam, pic, cam == SelectedItem ? 1 : alpha, mask);
        }
        // a hidden / muted camera clip that is selected is shown as a faint frame, so it can still be placed
        if (SelectedItem is CameraClip selCam && shownCameras.All(x => x.Camera != selCam) && CameraAtTime(selCam))
        {
            var (pic, mask) = CameraPicture(selCam);
            CameraOverlayRenderer.Draw(dc, selCam, pic, 0.35, mask);
        }

        // 1) blur / pixelate (from the frame below), then the other shapes
        var shownRect = new Rect(_zoom.Map(_baseRect.TopLeft), _zoom.Map(_baseRect.BottomRight));
        foreach (var sh in VisibleShapes().Where(x => x.IsCensor))
            CensorRenderer.Draw(dc, _baseFrame, shownRect, BoxOf(sh), sh.Kind == ShapeKind.Pixelate, sh.CensorStrength, H);
        foreach (var sh in VisibleShapes().Where(x => !x.IsCensor))
        {
            // the selected item is shown fully opaque so it can be edited during its fades
            dc.PushOpacity(sh == SelectedItem ? 1 : FadeAlpha(Time, sh.Start, sh.Duration, sh.FadeIn, sh.FadeOut));
            ShapeRenderer.Draw(dc, sh, W, H);
            dc.Pop();
        }
        if (_draft != null) ShapeRenderer.Draw(dc, _draft, W, H);

        // 1b) separately recorded cursor
        if (proj != null) CursorRenderer.Draw(dc, proj, Time);

        // 2) mouse click effects
        if (proj != null)
        {
            double radius = ClickEffectRenderer.Radius(proj.OutputHeight, proj.ClickEffectSize);
            foreach (var (click, progress) in ClickEffectRenderer.ActiveAt(proj, Time))
                ClickEffectRenderer.Draw(dc, click.Position, click.Kind, progress,
                    TextBoxRenderer.ParseColor(proj.ClickColor(click.Kind), Colors.White), radius);
        }

        // 2b) keyboard shortcuts
        if (proj != null)
            foreach (var k in KeystrokeRenderer.PlaceAll(proj).Where(k => Time >= k.Start && Time < k.End))
                KeystrokeRenderer.Draw(dc, proj, k.Text, KeystrokeRenderer.Alpha(k, Time));

        // 3) text boxes
        foreach (var t in VisibleTexts())
        {
            dc.PushTransform(new TranslateTransform(t.X, t.Y));
            dc.PushOpacity(t == SelectedItem ? 1 : FadeAlpha(Time, t.Start, t.Duration, t.FadeIn, t.FadeOut));
            TextBoxRenderer.Draw(dc, t);
            dc.Pop();
            dc.Pop();
        }

        // 4) hover + selection decorations
        if (DrawKind == null && _hover != null && _hover != SelectedItem && IsVisible(_hover))
        {
            if (_hover is ShapeClip { IsLine: true } hl)
                dc.DrawLine(ScaledPen(HoverPen, s), new Point(hl.X1, hl.Y1), new Point(hl.X2, hl.Y2));
            else
                dc.DrawRectangle(null, ScaledPen(HoverPen, s), RectOfItem(_hover));
        }

        if (IsVisible(SelectedItem))
        {
            double hs = HandleScreenSize / s;
            var handlePen = ScaledPen(SelPen, s);
            if (SelectedItem is ShapeClip { IsLine: true } line)
            {
                // lines and arrows: one round handle per end point
                dc.DrawLine(ScaledPen(SelDashPen, s), new Point(line.X1, line.Y1), new Point(line.X2, line.Y2));
                dc.DrawEllipse(Brushes.White, handlePen, new Point(line.X1, line.Y1), hs * 0.65, hs * 0.65);
                dc.DrawEllipse(Brushes.White, handlePen, new Point(line.X2, line.Y2), hs * 0.65, hs * 0.65);
            }
            else if (SelectedItem != null)
            {
                var r = RectOfItem(SelectedItem);
                dc.DrawRectangle(null, ScaledPen(SelectedItem is TextClip ? SelPen : SelDashPen, s), r);
                foreach (var h in Handles(r, hs)) dc.DrawRectangle(Brushes.White, handlePen, h);
            }
        }

        // 5) selected zoom: everything outside the zoomed window is darkened
        if (SelectedItem is ZoomClip zc)
        {
            var win = ZoomWindow(zc);
            var veil = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), new RectangleGeometry(win));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), null, veil);
            var label = new FormattedText(L.F("Zoom {0:0.0#}×", zc.Scale), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 14 / s, Brushes.White, 1);
            dc.DrawText(label, new Point(win.X + 6 / s, win.Y + 4 / s));
        }

        if (_guideX is double gx) dc.DrawLine(ScaledPen(GuidePen, s), new Point(gx, 0), new Point(gx, ActualHeight));
        if (_guideY is double gy) dc.DrawLine(ScaledPen(GuidePen, s), new Point(0, gy), new Point(ActualWidth, gy));
    }

    // =====================================================================
    //  Hit testing
    // =====================================================================

    private static IEnumerable<Rect> Handles(Rect r, double hs) =>
        Views.SelectionVisual.Handles(r).Select(h => new Rect(h.X + h.Width / 2 - hs / 2, h.Y + h.Height / 2 - hs / 2, hs, hs));

    private int HitHandle(Rect r, Point p)
    {
        double hs = (HandleScreenSize + 8) / ScreenScale;
        int i = 0;
        foreach (var h in Handles(r, hs))
        {
            if (h.Contains(p)) return i;
            i++;
        }
        return -1;
    }

    /// <summary>0 = start point, 1 = end point, -1 = none.</summary>
    private int HitEndpoint(ShapeClip s, Point p)
    {
        double r = (HandleScreenSize + 8) / ScreenScale / 2;
        if ((p - new Point(s.X2, s.Y2)).Length <= r) return 1; // the tip wins if both overlap
        if ((p - new Point(s.X1, s.Y1)).Length <= r) return 0;
        return -1;
    }

    /// <summary>Top-most item under the point: text boxes first (they are drawn on top), then shapes.</summary>
    private object? HitItem(Point p)
    {
        // a selected zoom is edited on top of everything
        if (SelectedItem is ZoomClip z && ZoomWindow(z).Contains(p)) return z;
        var text = VisibleTexts().Reverse().FirstOrDefault(t => RectOf(t).Contains(p));
        if (text != null) return text;
        double tol = PickScreenPixels / ScreenScale;
        var shape = VisibleShapes().Reverse().FirstOrDefault(sh => ShapeRenderer.HitTest(sh, p, tol, sh == SelectedItem));
        if (shape != null) return shape;
        // camera overlays lie below all annotations; the selected one is hittable even when hidden
        if (SelectedItem is CameraClip sc && CameraAtTime(sc) && sc.Bounds.Contains(p)) return sc;
        return VisibleCameras().Reverse().Select(x => x.Camera).FirstOrDefault(c => c.Bounds.Contains(p));
    }

    // =====================================================================
    //  Mouse
    // =====================================================================

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        _down = p;

        if (DrawKind is ShapeKind kind)
        {
            _draft = DraftFactory?.Invoke(kind) ?? new ShapeClip { Kind = kind };
            _draft.Kind = kind;
            _draft.SetPoints(p.X, p.Y, p.X, p.Y);
            _op = Op.Draw;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (IsVisible(SelectedItem))
        {
            if (SelectedItem is ShapeClip { IsLine: true } line)
            {
                int ep = HitEndpoint(line, p);
                if (ep >= 0) { Begin(line, Op.Endpoint, ep); e.Handled = true; return; }
            }
            else if (SelectedItem != null)
            {
                int h = HitHandle(RectOfItem(SelectedItem), p);
                if (h >= 0) { Begin(SelectedItem, Op.Resize, h); e.Handled = true; return; }
            }
        }

        var hit = HitItem(p);
        if (hit != null)
        {
            SelectedItem = hit;
            if (e.ClickCount == 2 && hit is TextClip tc) { EditTextRequested?.Invoke(this, tc); e.Handled = true; return; }
            Begin(hit, Op.Move, -1);
        }
        else
        {
            SelectedItem = null;
        }
        e.Handled = true;
    }

    private void Begin(object item, Op op, int handle)
    {
        _active = item;
        _op = op;
        _handle = handle;
        _startRect = RectOfItem(item);
        if (item is ShapeClip s)
        {
            _startP1 = new Point(s.X1, s.Y1);
            _startP2 = new Point(s.X2, s.Y2);
        }
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);

        if (_op == Op.None || e.LeftButton != MouseButtonState.Pressed)
        {
            if (_op != Op.None) FinishOperation(p);
            var hover = DrawKind == null ? HitItem(p) : null;
            if (hover != _hover) { _hover = hover; InvalidateVisual(); }
            Cursor = CursorFor(p);
            return;
        }

        var d = p - _down;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _guideX = _guideY = null;

        switch (_op)
        {
            case Op.Draw when _draft != null:
            {
                var b = ClampToCanvas(p);
                if (shift) b = _draft.IsLine ? Snap45(_down, b) : Square(_down, b);
                _draft.SetPoints(_down.X, _down.Y, b.X, b.Y);
                break;
            }
            case Op.Move when _active != null:
            {
                var r = _startRect;
                r.Offset(d);
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) SnapRect(ref r);
                var delta = r.TopLeft - _startRect.TopLeft;
                if (_active is TextClip t) { t.X = r.X; t.Y = r.Y; }
                else if (_active is ShapeClip s) s.SetPoints(_startP1.X + delta.X, _startP1.Y + delta.Y, _startP2.X + delta.X, _startP2.Y + delta.Y);
                else if (_active is CameraClip c) { c.X = r.X; c.Y = r.Y; }
                else if (_active is ZoomClip zm) { zm.CenterX = r.X + r.Width / 2; zm.CenterY = r.Y + r.Height / 2; }
                break;
            }
            case Op.Resize when _active is ZoomClip zr:
            {
                // the zoom window keeps the video's aspect ratio; a smaller window = a stronger zoom
                var r = Views.SelectionVisual.Resize(_startRect, _handle, d, 32);
                double ratio = _startRect.Width / Math.Max(1, _startRect.Height);
                double vw = Project?.OutputWidth > 0 ? Project.OutputWidth : ActualWidth;
                double w = Math.Clamp(_handle is 1 or 5 ? r.Height * ratio : r.Width, vw / 4, vw / 1.1);
                double h = w / ratio;
                bool leftMoved = Math.Abs(r.Left - _startRect.Left) > 0.01, topMoved = Math.Abs(r.Top - _startRect.Top) > 0.01;
                double x = leftMoved ? _startRect.Right - w : _startRect.Left;
                double y = topMoved ? _startRect.Bottom - h : _startRect.Top;
                zr.Scale = vw / w;
                zr.CenterX = x + w / 2;
                zr.CenterY = y + h / 2;
                break;
            }
            case Op.Resize when _active is CameraClip cam:
            {
                // the camera keeps its aspect ratio; the corner / edge opposite the handle stays in place
                var r = Views.SelectionVisual.Resize(_startRect, _handle, d, 32);
                double ratio = _startRect.Width / Math.Max(1, _startRect.Height);
                double w = _handle is 1 or 5 ? r.Height * ratio : r.Width;
                w = Math.Max(32, w);
                double h = w / ratio;
                bool leftMoved = Math.Abs(r.Left - _startRect.Left) > 0.01, topMoved = Math.Abs(r.Top - _startRect.Top) > 0.01;
                double x = leftMoved ? _startRect.Right - w : _startRect.Left;
                double y = topMoved ? _startRect.Bottom - h : _startRect.Top;
                if (_handle is 1 or 5) x = _startRect.Left + (_startRect.Width - w) / 2; // top / bottom edge: grow around the centre
                cam.SetBounds(x, y, w);
                break;
            }
            case Op.Resize when _active != null:
            {
                var r = Views.SelectionVisual.Resize(_startRect, _handle, d, _active is TextClip ? 24 : 6);
                if (shift)
                {
                    // keep the aspect ratio
                    double ratio = _startRect.Width / Math.Max(1, _startRect.Height);
                    if (_handle is 1 or 5) r.Width = r.Height * ratio; else r.Height = r.Width / ratio;
                }
                if (_active is TextClip t) { t.X = r.X; t.Y = r.Y; t.Width = r.Width; t.Height = r.Height; }
                else if (_active is ShapeClip s) s.SetPoints(r.Left, r.Top, r.Right, r.Bottom);
                break;
            }
            case Op.Endpoint when _active is ShapeClip s:
            {
                var other = _handle == 0 ? _startP2 : _startP1;
                var np = ClampToCanvas((_handle == 0 ? _startP1 : _startP2) + d);
                if (shift) np = Snap45(other, np);
                if (_handle == 0) s.SetPoints(np.X, np.Y, s.X2, s.Y2);
                else s.SetPoints(s.X1, s.Y1, np.X, np.Y);
                break;
            }
        }
        InvalidateVisual();
    }

    /// <summary>Snaps the left / centre / right and top / centre / bottom edges to the video's edges and centre.</summary>
    private void SnapRect(ref Rect r)
    {
        double snap = SnapScreenPixels / ScreenScale;
        double W = ActualWidth, H = ActualHeight;
        foreach (var (edge, target) in new[] { (r.Left, 0.0), (r.Left + r.Width / 2, W / 2), (r.Right, W) })
            if (Math.Abs(edge - target) < snap) { r.X += target - edge; _guideX = target; break; }
        foreach (var (edge, target) in new[] { (r.Top, 0.0), (r.Top + r.Height / 2, H / 2), (r.Bottom, H) })
            if (Math.Abs(edge - target) < snap) { r.Y += target - edge; _guideY = target; break; }
    }

    private Point ClampToCanvas(Point p) => new(Math.Clamp(p.X, 0, ActualWidth), Math.Clamp(p.Y, 0, ActualHeight));

    /// <summary>Restricts a line to 0°, 45°, 90° … around <paramref name="origin"/>.</summary>
    private static Point Snap45(Point origin, Point p)
    {
        var v = p - origin;
        double len = v.Length;
        if (len < 0.5) return p;
        double step = Math.PI / 4;
        double angle = Math.Round(Math.Atan2(v.Y, v.X) / step) * step;
        return origin + new Vector(Math.Cos(angle) * len, Math.Sin(angle) * len);
    }

    /// <summary>Makes the box spanned by the two points square (perfect circle for ellipses).</summary>
    private static Point Square(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double m = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Point(a.X + (dx < 0 ? -m : m), a.Y + (dy < 0 ? -m : m));
    }

    private Cursor? CursorFor(Point p)
    {
        if (DrawKind != null) return Cursors.Cross;
        if (IsVisible(SelectedItem))
        {
            if (SelectedItem is ShapeClip { IsLine: true } line)
            {
                if (HitEndpoint(line, p) >= 0) return Cursors.Cross;
            }
            else if (SelectedItem != null)
            {
                int h = HitHandle(RectOfItem(SelectedItem), p);
                if (h >= 0) return Views.SelectionVisual.HandleCursor(h);
            }
        }
        return HitItem(p) != null ? Cursors.SizeAll : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        FinishOperation(e.GetPosition(this));
    }

    private void FinishOperation(Point p)
    {
        if (_op == Op.Draw && _draft != null)
        {
            var draft = _draft;
            _draft = null;
            // a simple click (no drag) creates the figure in a sensible default size at that spot
            if ((p - _down).Length * ScreenScale < 6) ApplyDefaultGeometry(draft, _down);
            DrawKind = null;
            End();
            Cursor = null;
            DrawModeChanged?.Invoke(this, EventArgs.Empty);
            ShapeDrawn?.Invoke(this, draft);
            return;
        }
        End();
    }

    private void ApplyDefaultGeometry(ShapeClip s, Point at)
    {
        double W = ActualWidth, H = ActualHeight;
        if (s.IsLine)
        {
            // the tip is where the user clicked; the arrow comes from the direction of the video centre
            var center = new Point(W / 2, H / 2);
            var dir = center - at;
            if (dir.Length < 1) dir = new Vector(-1, -1);
            dir.Normalize();
            var start = ClampToCanvas(at + dir * Math.Min(W, H) * 0.22);
            s.SetPoints(start.X, start.Y, at.X, at.Y);
            return;
        }
        double w = s.IsSpotlight ? W * 0.3 : W * 0.18;
        double h = s.IsSpotlight ? H * 0.3 : H * 0.16;
        double x = Math.Clamp(at.X - w / 2, 0, Math.Max(0, W - w));
        double y = Math.Clamp(at.Y - h / 2, 0, Math.Max(0, H - h));
        s.SetPoints(x, y, x + w, y + h);
    }

    private void End()
    {
        _op = Op.None;
        _active = null;
        _guideX = _guideY = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }

    /// <summary>Arrow keys nudge the selected item (Shift = 10 px); Esc leaves draw mode.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && DrawKind != null) { CancelDraw(); e.Handled = true; return; }
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        (double dx, double dy) = e.Key switch
        {
            Key.Left => (-step, 0.0),
            Key.Right => (step, 0.0),
            Key.Up => (0.0, -step),
            Key.Down => (0.0, step),
            _ => (0.0, 0.0),
        };
        if (dx == 0 && dy == 0) return;
        switch (SelectedItem)
        {
            case TextClip t: t.X += dx; t.Y += dy; break;
            case ShapeClip s: s.SetPoints(s.X1 + dx, s.Y1 + dy, s.X2 + dx, s.Y2 + dy); break;
            case CameraClip c: c.X += dx; c.Y += dy; break;
            case ZoomClip z: z.CenterX += dx; z.CenterY += dy; break;
            default: return;
        }
        e.Handled = true;
    }
}
