using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AF.ScreenRecorder.Native;

namespace AF.ScreenRecorder.Views;

/// <summary>Opens one overlay per monitor and returns the chosen region in physical screen pixels.</summary>
public static class RegionSelector
{
    /// <summary>
    /// "Voice track" toggle of the action bar: record the microphone onto the separate voice track.
    /// Set before <see cref="SelectAsync"/> (initial state) and read afterwards (the user's choice).
    /// </summary>
    public static bool SeparateVoice { get; set; }

    /// <summary>"Camera" toggle of the action bar: record the camera onto the camera track (same use as <see cref="SeparateVoice"/>).</summary>
    public static bool RecordCamera { get; set; }

    /// <summary>Name of the camera shown in the toggle's tooltip (null = no camera found).</summary>
    public static string? CameraName { get; set; }

    /// <param name="previous">Area of the last recording in this session – it is pre-selected so the
    /// next recording step can start at exactly the same place (Enter / Record).</param>
    public static Task<Int32Rect?> SelectAsync(Int32Rect? previous = null)
    {
        var tcs = new TaskCompletionSource<Int32Rect?>();
        var windows = NativeMethods.GetTopLevelWindows();
        var overlays = new List<RegionOverlayWindow>();

        void Finish(Int32Rect? result)
        {
            if (tcs.Task.IsCompleted) return;
            foreach (var o in overlays.ToList()) o.Close();
            tcs.TrySetResult(result);
        }

        foreach (var m in NativeMethods.GetMonitors())
        {
            // restore only if the old area still lies completely on this monitor
            var restore = previous is { } pr && pr.Width > 0 && pr.Height > 0 &&
                          m.Bounds.Contains(pr.X, pr.Y) && m.Bounds.Contains(pr.X + pr.Width - 1, pr.Y + pr.Height - 1)
                ? previous : null;
            var w = new RegionOverlayWindow(m, windows, overlays, Finish, restore);
            overlays.Add(w);
            w.Show();
        }

        // keyboard focus to the overlay with the restored area, otherwise to the one under the mouse
        NativeMethods.GetCursorPos(out var p);
        var target = overlays.FirstOrDefault(o => o.HasRestoredArea)
                     ?? overlays.FirstOrDefault(o => o.Monitor.Bounds.Contains(p.X, p.Y)) ?? overlays.FirstOrDefault();
        target?.Activate();
        return tcs.Task;
    }

    private static bool Contains(this Int32Rect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;
}

public partial class RegionOverlayWindow : Window
{
    private enum Mode { Idle, Pending, Drawing, Selected, Moving, Resizing }

    private readonly IReadOnlyList<TopWindow> _windows;
    private readonly List<RegionOverlayWindow> _siblings;
    private readonly Action<Int32Rect?> _finish;
    private Mode _mode = Mode.Idle;
    private Point _anchor;
    private Rect _startRect;
    private int _handle = -1;
    private Rect? _hover;
    private string _hoverTitle = "";
    private const double MinSize = 16;

    // area of the previous recording step (physical pixels) and whether it is still unchanged
    private readonly Int32Rect? _restore;
    // exact physical rectangle of the selection while the user hasn't changed it by hand
    // (restored previous area or a 16:9 adjustment) – avoids DIP rounding of ±1 px
    private Int32Rect? _exact;

    public MonitorInfo Monitor { get; }
    public bool HasRestoredArea => _restore != null;

    public RegionOverlayWindow(MonitorInfo monitor, IReadOnlyList<TopWindow> windows, List<RegionOverlayWindow> siblings,
        Action<Int32Rect?> finish, Int32Rect? restore = null)
    {
        Monitor = monitor;
        _restore = restore;
        _windows = windows;
        _siblings = siblings;
        _finish = finish;
        InitializeComponent();

        // rough DIP position first, exact physical placement once the HWND exists
        Left = monitor.Bounds.X; Top = monitor.Bounds.Y; Width = monitor.Bounds.Width; Height = monitor.Bounds.Height;
        SourceInitialized += (_, _) => PlaceOnMonitor();
        Loaded += (_, _) =>
        {
            PlaceOnMonitor();
            UpdateHover(Mouse.GetPosition(this));
            // after the window has its final (DPI-correct) size
            if (_restore != null) Dispatcher.BeginInvoke(new Action(RestorePreviousArea), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(PlaceOnMonitor));

        ActionBar.MouseLeftButtonDown += (_, e) => e.Handled = true; // clicks on the bar never start a new selection
        Root.MouseLeftButtonDown += OnDown;
        Root.MouseMove += OnMove;
        Root.MouseLeftButtonUp += OnUp;
        KeyDown += OnKey;
        Closed += (_, _) => _siblings.Remove(this);
    }

    private void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.MoveWindowPhysical(hwnd, Monitor.Bounds);
    }

    // ---------------- coordinate conversion ----------------

    private Rect PhysicalToDip(Int32Rect r)
    {
        var a = PointFromScreen(new Point(r.X, r.Y));
        var b = PointFromScreen(new Point(r.X + r.Width, r.Y + r.Height));
        return new Rect(a, b);
    }

    private Int32Rect DipToPhysical(Rect r)
    {
        var a = PointToScreen(r.TopLeft);
        var b = PointToScreen(r.BottomRight);
        int x1 = (int)Math.Round(a.X), y1 = (int)Math.Round(a.Y), x2 = (int)Math.Round(b.X), y2 = (int)Math.Round(b.Y);
        var m = Monitor.Bounds;
        x1 = Math.Clamp(x1, m.X, m.X + m.Width); x2 = Math.Clamp(x2, m.X, m.X + m.Width);
        y1 = Math.Clamp(y1, m.Y, m.Y + m.Height); y2 = Math.Clamp(y2, m.Y, m.Y + m.Height);
        return new Int32Rect(x1, y1, (x2 - x1) & ~1, (y2 - y1) & ~1);
    }

    private Rect Bounds => new(0, 0, ActualWidth, ActualHeight);

    // ---------------- selection state ----------------

    private Rect? Selection
    {
        get => Layer.Selection;
        set
        {
            Layer.Selection = value;
            UpdateActionBar();
        }
    }

    /// <summary>Shows the area of the previous recording step as the current selection.</summary>
    private void RestorePreviousArea()
    {
        if (_restore is not Int32Rect r) return;
        SelectRect(PhysicalToDip(r));
        if (Selection == null) return;
        _exact = r;
        RestoredBadge.Visibility = Visibility.Visible;
        UpdateActionBar();
        Activate();
        Focus();
    }

    /// <summary>Called whenever the user changes the selection – from then on the DIP selection is used.</summary>
    private void ForgetRestoredArea()
    {
        if (_exact == null) return;
        _exact = null;
        RestoredBadge.Visibility = Visibility.Collapsed;
    }

    // ---------------- 16:9 ----------------

    /// <summary>
    /// Adjusts the selection to exactly 16:9 (in real pixels), keeping its centre. The width is kept if the
    /// result fits on the monitor, otherwise the height; the size is a multiple of 32 × 18, so it stays exactly
    /// 16:9 with even dimensions (needed by the video encoder).
    /// </summary>
    private void MakeSixteenByNine()
    {
        if (Selection is not Rect sel) { SelectRect(Bounds); if (Selection is not Rect s2) return; sel = s2; }
        var cur = _exact ?? DipToPhysical(sel);
        var mon = Monitor.Bounds;

        int units = Math.Max(2, cur.Width / 32);                     // keep the width: width = units × 32, height = units × 18
        if (units * 18 > mon.Height) units = Math.Max(2, mon.Height / 18);
        if (units * 32 > mon.Width) units = Math.Max(2, mon.Width / 32);
        int w = units * 32, h = units * 18;

        int cx = cur.X + cur.Width / 2, cy = cur.Y + cur.Height / 2;
        int x = Math.Clamp(cx - w / 2, mon.X, mon.X + mon.Width - w);
        int y = Math.Clamp(cy - h / 2, mon.Y, mon.Y + mon.Height - h);
        var target = new Int32Rect(x, y, w, h);

        SelectRect(PhysicalToDip(target));   // also clears the "last area" state
        _exact = target;
        UpdateActionBar();
        Layer.InvalidateVisual();
    }

    private void Aspect169_Click(object sender, RoutedEventArgs e) => MakeSixteenByNine();

    internal void ClearSelection()
    {
        ForgetRestoredArea();
        _mode = Mode.Idle;
        Selection = null;
        Layer.Hover = null;
        Layer.InvalidateVisual();
    }

    private void SelectRect(Rect r)
    {
        ForgetRestoredArea();
        foreach (var s in _siblings.Where(s => s != this)) s.ClearSelection();
        r.Intersect(Bounds);
        if (r.IsEmpty || r.Width < MinSize || r.Height < MinSize) return;
        _mode = Mode.Selected;
        Selection = r;
        Layer.Hover = null;
        Hint.Visibility = Visibility.Collapsed;
        Layer.InvalidateVisual();
    }

    private void VoiceToggle_Click(object sender, RoutedEventArgs e) => RegionSelector.SeparateVoice = VoiceToggle.IsChecked == true;

    private void CameraToggle_Click(object sender, RoutedEventArgs e) => RegionSelector.RecordCamera = CameraToggle.IsChecked == true;

    private void UpdateActionBar()
    {
        VoiceToggle.IsChecked = RegionSelector.SeparateVoice; // shared by the overlays of all monitors
        CameraToggle.IsChecked = RegionSelector.RecordCamera && RegionSelector.CameraName != null;
        CameraToggle.IsEnabled = RegionSelector.CameraName != null;
        CameraToggleText.Text = RegionSelector.CameraName == null ? L.T("No camera") : L.T("Camera");
        if (Selection is not Rect r)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hint.Visibility = Visibility.Visible;
            return;
        }
        var phys = _exact is Int32Rect exact ? exact : DipToPhysical(r);
        SizeText.Text = string.Format(CultureInfo.InvariantCulture, "{0} × {1}", phys.Width, phys.Height)
                        + (phys.Width * 9 == phys.Height * 16 ? "  ·  16:9" : "");
        Layer.SizeLabel = SizeText.Text;
        ActionBar.Visibility = Visibility.Visible;
        ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ActionBar.DesiredSize;
        double x = Math.Clamp(r.Left + (r.Width - size.Width) / 2, 8, Math.Max(8, ActualWidth - size.Width - 8));
        double y = r.Bottom + 12;
        if (y + size.Height > ActualHeight - 8) y = r.Top - size.Height - 12;     // above
        if (y < 8) y = r.Bottom - size.Height - 12;                              // inside
        Canvas.SetLeft(ActionBar, x);
        Canvas.SetTop(ActionBar, y);
    }

    // ---------------- hover detection ----------------

    private void UpdateHover(Point p)
    {
        if (_mode != Mode.Idle) return;
        var screen = PointToScreen(p);
        var hit = _windows.FirstOrDefault(w =>
            screen.X >= w.Bounds.X && screen.X < w.Bounds.X + w.Bounds.Width &&
            screen.Y >= w.Bounds.Y && screen.Y < w.Bounds.Y + w.Bounds.Height);
        Rect r;
        if (hit != null)
        {
            r = PhysicalToDip(hit.Bounds);
            r.Intersect(Bounds);
            _hoverTitle = string.IsNullOrWhiteSpace(hit.Title) ? L.T("Window") : hit.Title;
        }
        else
        {
            r = Bounds;
            _hoverTitle = L.T("Entire screen");
        }
        _hover = r.IsEmpty ? Bounds : r;
        Layer.Hover = _hover;
        Layer.HoverLabel = _hoverTitle;
        Layer.CursorPos = p;
        Layer.InvalidateVisual();
    }

    // ---------------- mouse ----------------

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.ClickCount == 2 && Selection is Rect sel && sel.Contains(p)) { Confirm(); return; }

        if (_mode == Mode.Selected && Selection is Rect s)
        {
            _handle = SelectionVisual.HitHandle(s, p);
            if (_handle >= 0) { _mode = Mode.Resizing; _anchor = p; _startRect = s; Root.CaptureMouse(); return; }
            if (s.Contains(p)) { _mode = Mode.Moving; _anchor = p; _startRect = s; Root.CaptureMouse(); return; }
        }
        _mode = Mode.Pending;
        _anchor = p;
        Root.CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        Layer.CursorPos = p;
        switch (_mode)
        {
            case Mode.Idle:
                UpdateHover(p);
                break;
            case Mode.Pending:
                if ((p - _anchor).Length > 4)
                {
                    foreach (var s in _siblings.Where(s => s != this)) s.ClearSelection();
                    _mode = Mode.Drawing;
                    Layer.Hover = null;
                    Hint.Visibility = Visibility.Collapsed;
                }
                break;
            case Mode.Drawing:
                Selection = Clamp(new Rect(_anchor, p));
                break;
            case Mode.Moving:
                var r = _startRect;
                r.Offset(p - _anchor);
                r.X = Math.Clamp(r.X, 0, Math.Max(0, ActualWidth - r.Width));
                r.Y = Math.Clamp(r.Y, 0, Math.Max(0, ActualHeight - r.Height));
                if (_exact is Int32Rect ex)
                {
                    // moving keeps the exact pixel size (e.g. 16:9) – only the position changes
                    var tl = DipToPhysical(r);
                    var mon = Monitor.Bounds;
                    _exact = new Int32Rect(Math.Clamp(tl.X, mon.X, mon.X + mon.Width - ex.Width),
                                           Math.Clamp(tl.Y, mon.Y, mon.Y + mon.Height - ex.Height), ex.Width, ex.Height);
                    RestoredBadge.Visibility = Visibility.Collapsed; // no longer the same place
                }
                Selection = r;
                break;
            case Mode.Resizing:
                ForgetRestoredArea();
                Selection = Clamp(SelectionVisual.Resize(_startRect, _handle, p - _anchor, MinSize));
                break;
            case Mode.Selected:
                if (Selection is Rect sel)
                {
                    int h = SelectionVisual.HitHandle(sel, p);
                    Cursor = h >= 0 ? SelectionVisual.HandleCursor(h) : sel.Contains(p) ? Cursors.SizeAll : Cursors.Cross;
                }
                break;
        }
        Layer.InvalidateVisual();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        Root.ReleaseMouseCapture();
        switch (_mode)
        {
            case Mode.Pending:
                // a click: take the hovered window (or the whole screen)
                _mode = Mode.Idle;
                UpdateHover(e.GetPosition(this));
                if (_hover is Rect h) SelectRect(h);
                break;
            case Mode.Drawing:
                if (Selection is Rect r && r.Width >= MinSize && r.Height >= MinSize) SelectRect(r);
                else ClearSelection();
                break;
            case Mode.Moving:
            case Mode.Resizing:
                _mode = Mode.Selected;
                break;
        }
        Layer.InvalidateVisual();
    }

    private Rect Clamp(Rect r)
    {
        r.Intersect(Bounds);
        return r.IsEmpty ? new Rect(_anchor, new Size(0, 0)) : r;
    }

    // ---------------- keyboard / buttons ----------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                if (_mode == Mode.Selected) { ClearSelection(); UpdateHover(Mouse.GetPosition(this)); }
                else _finish(null);
                e.Handled = true;
                break;
            case Key.Enter:
                if (Selection != null) Confirm();
                else if (_siblings.FirstOrDefault(s => s.Selection != null) is { } other) other.Confirm();
                e.Handled = true;
                break;
            case Key.F:
                SelectRect(Bounds);
                e.Handled = true;
                break;
            case Key.A:
                MakeSixteenByNine();
                e.Handled = true;
                break;
        }
    }

    private void Confirm()
    {
        if (Selection is not Rect r) return;
        // unchanged restored area: use the exact old pixels, so all recording steps have identical size
        var phys = _exact is Int32Rect exact ? exact : DipToPhysical(r);
        if (phys.Width < 32 || phys.Height < 32)
        {
            MessageBox.Show(this, L.T("The selected area is too small. Please select at least 32 × 32 pixels."), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _finish(phys);
    }

    private void Record_Click(object sender, RoutedEventArgs e) => Confirm();
    private void FullScreen_Click(object sender, RoutedEventArgs e) => SelectRect(Bounds);
    private void Reselect_Click(object sender, RoutedEventArgs e) { ClearSelection(); UpdateHover(Mouse.GetPosition(this)); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => _finish(null);
}

/// <summary>Draws the dimmed screen, the selection with handles and the size / window labels.</summary>
public sealed class SelectionVisual : FrameworkElement
{
    private static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)));
    private static readonly Brush HoverDim = Frozen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)));
    private static readonly Brush Accent = Frozen(new SolidColorBrush(Color.FromRgb(0x4F, 0x8C, 0xFF)));
    private static readonly Brush LabelBg = Frozen(new SolidColorBrush(Color.FromArgb(230, 0x1A, 0x1D, 0x24)));
    private static readonly Pen AccentPen = FrozenPen(new Pen(Accent, 2));
    private static readonly Pen CrossPen = FrozenPen(new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1));
    private const double HandleSize = 10;

    public Rect? Selection { get; set; }
    public Rect? Hover { get; set; }
    public string HoverLabel { get; set; } = "";
    public string SizeLabel { get; set; } = "";
    public Point CursorPos { get; set; }

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(0, 0, ActualWidth, ActualHeight);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (Selection is Rect s)
        {
            dc.DrawGeometry(Dim, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(s)));
            dc.DrawRectangle(null, AccentPen, s);
            foreach (var handle in Handles(s))
                dc.DrawRectangle(Brushes.White, AccentPen, handle);
            DrawLabel(dc, SizeLabel, new Point(s.Left, s.Top - 30 < 4 ? s.Top + 6 : s.Top - 30), dip);
        }
        else if (Hover is Rect h)
        {
            dc.DrawGeometry(HoverDim, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(h)));
            var inner = h; inner.Inflate(-1, -1);
            if (inner.Width > 0 && inner.Height > 0) dc.DrawRectangle(null, AccentPen, inner);
            DrawLabel(dc, HoverLabel, new Point(h.Left + 8, h.Top + 8), dip);
            dc.DrawLine(CrossPen, new Point(CursorPos.X, 0), new Point(CursorPos.X, ActualHeight));
            dc.DrawLine(CrossPen, new Point(0, CursorPos.Y), new Point(ActualWidth, CursorPos.Y));
        }
        else
        {
            dc.DrawRectangle(Dim, null, all);
        }
    }

    private static void DrawLabel(DrawingContext dc, string text, Point at, double dip)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > 60) text = text[..57] + "…";
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 13, Brushes.White, dip);
        var bg = new Rect(at.X, at.Y, ft.Width + 16, ft.Height + 8);
        dc.DrawRoundedRectangle(LabelBg, null, bg, 6, 6);
        dc.DrawText(ft, new Point(at.X + 8, at.Y + 4));
    }

    /// <summary>Handle order: 0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L.</summary>
    public static IEnumerable<Rect> Handles(Rect r)
    {
        double hs = HandleSize, o = hs / 2;
        var pts = new[]
        {
            new Point(r.Left, r.Top), new Point(r.Left + r.Width / 2, r.Top), new Point(r.Right, r.Top),
            new Point(r.Right, r.Top + r.Height / 2), new Point(r.Right, r.Bottom), new Point(r.Left + r.Width / 2, r.Bottom),
            new Point(r.Left, r.Bottom), new Point(r.Left, r.Top + r.Height / 2),
        };
        return pts.Select(p => new Rect(p.X - o, p.Y - o, hs, hs));
    }

    public static int HitHandle(Rect r, Point p)
    {
        int i = 0;
        foreach (var h in Handles(r))
        {
            var big = h; big.Inflate(4, 4);
            if (big.Contains(p)) return i;
            i++;
        }
        return -1;
    }

    public static Cursor HandleCursor(int h) => h switch
    {
        0 or 4 => Cursors.SizeNWSE,
        2 or 6 => Cursors.SizeNESW,
        1 or 5 => Cursors.SizeNS,
        _ => Cursors.SizeWE,
    };

    public static Rect Resize(Rect r, int handle, Vector d, double min)
    {
        double l = r.Left, t = r.Top, rr = r.Right, b = r.Bottom;
        if (handle is 0 or 6 or 7) l = Math.Min(l + d.X, rr - min);
        if (handle is 2 or 3 or 4) rr = Math.Max(rr + d.X, l + min);
        if (handle is 0 or 1 or 2) t = Math.Min(t + d.Y, b - min);
        if (handle is 4 or 5 or 6) b = Math.Max(b + d.Y, t + min);
        return new Rect(new Point(l, t), new Point(rr, b));
    }
}
