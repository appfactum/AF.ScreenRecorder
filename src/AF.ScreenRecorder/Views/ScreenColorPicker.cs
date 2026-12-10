using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Native;

namespace AF.ScreenRecorder.Views;

/// <summary>
/// Eyedropper: freezes the whole desktop (all monitors) in a screenshot, shows a magnifier at the mouse
/// and returns the colour of the clicked pixel. Esc or right-click cancels.
/// </summary>
public static class ScreenColorPicker
{
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    /// <summary>Frozen copy of the virtual desktop in physical pixels.</summary>
    internal sealed class Snapshot
    {
        public required BitmapSource Image { get; init; }
        public required int[] Pixels { get; init; }   // BGRA
        public required Int32Rect Bounds { get; init; } // virtual screen, physical pixels

        public Color ColorAt(int screenX, int screenY)
        {
            int x = Math.Clamp(screenX - Bounds.X, 0, Bounds.Width - 1);
            int y = Math.Clamp(screenY - Bounds.Y, 0, Bounds.Height - 1);
            int v = Pixels[y * Bounds.Width + x];
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }
    }

    private static Snapshot Capture()
    {
        var b = new Int32Rect(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                              GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, b.Width, b.Height);
        try
        {
            var old = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, b.Width, b.Height, screen, b.X, b.Y, SRCCOPY | CAPTUREBLT);
            SelectObject(mem, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixels = new int[b.Width * b.Height];
            bgra.CopyPixels(pixels, b.Width * 4, 0);
            var frozen = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgra32, null, pixels, b.Width * 4);
            frozen.Freeze();
            return new Snapshot { Image = frozen, Pixels = pixels, Bounds = b };
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>Lets the user click any point of the screen; returns its colour or null (cancelled).</summary>
    public static Task<Color?> PickAsync()
    {
        var tcs = new TaskCompletionSource<Color?>();
        Snapshot shot;
        try { shot = Capture(); }
        catch { tcs.SetResult(null); return tcs.Task; }

        var windows = new List<ScreenColorPickerWindow>();
        void Finish(Color? c)
        {
            if (tcs.Task.IsCompleted) return;
            foreach (var w in windows.ToList()) w.Close();
            tcs.TrySetResult(c);
        }
        foreach (var m in NativeMethods.GetMonitors())
        {
            var w = new ScreenColorPickerWindow(shot, m, Finish);
            windows.Add(w);
            w.Show();
        }
        NativeMethods.GetCursorPos(out var p);
        (windows.FirstOrDefault(w => p.X >= w.Monitor.Bounds.X && p.X < w.Monitor.Bounds.X + w.Monitor.Bounds.Width &&
                                     p.Y >= w.Monitor.Bounds.Y && p.Y < w.Monitor.Bounds.Y + w.Monitor.Bounds.Height)
         ?? windows.FirstOrDefault())?.Activate();
        return tcs.Task;
    }
}

/// <summary>One full-screen window per monitor showing the frozen screenshot plus a magnifier.</summary>
internal sealed class ScreenColorPickerWindow : Window
{
    private const int LensPixels = 11;   // odd → centre pixel
    private const double LensZoom = 11;  // on-screen size of one pixel in the lens
    private readonly ScreenColorPicker.Snapshot _shot;
    private readonly Action<Color?> _finish;
    private readonly Canvas _canvas = new();
    private readonly Border _lens;
    private readonly Image _lensImage = new() { Stretch = Stretch.Fill };
    private readonly Border _swatch = new() { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), BorderBrush = Brushes.White, BorderThickness = new Thickness(1) };
    private readonly TextBlock _hex = new() { Foreground = Brushes.White, FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    public MonitorInfo Monitor { get; }

    public ScreenColorPickerWindow(ScreenColorPicker.Snapshot shot, MonitorInfo monitor, Action<Color?> finish)
    {
        _shot = shot;
        _finish = finish;
        Monitor = monitor;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = monitor.Bounds.X; Top = monitor.Bounds.Y; Width = monitor.Bounds.Width; Height = monitor.Bounds.Height;
        Cursor = Cursors.Cross;
        Background = Brushes.Black;
        Title = L.T("Pick a color");

        // the part of the screenshot that belongs to this monitor
        var crop = new Int32Rect(monitor.Bounds.X - shot.Bounds.X, monitor.Bounds.Y - shot.Bounds.Y, monitor.Bounds.Width, monitor.Bounds.Height);
        var background = new Image { Source = new CroppedBitmap(shot.Image, crop), Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(background, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetBitmapScalingMode(_lensImage, BitmapScalingMode.NearestNeighbor);

        double lensSize = LensPixels * LensZoom;
        var crosshair = new Border
        {
            Width = LensZoom + 2, Height = LensZoom + 2, BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 2, ShadowDepth = 0, Opacity = 1 },
        };
        _lens = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(240, 0x1A, 0x1D, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x4F, 0x8C, 0xFF)), BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(6), IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.6 },
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Width = lensSize, Height = lensSize, ClipToBounds = true, CornerRadius = new CornerRadius(6),
                                 Child = new Grid { Children = { _lensImage, crosshair } } },
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { _swatch, _hex } },
                    new TextBlock { Text = L.T("Click to pick · Esc to cancel"), Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0xA0, 0xAE)),
                                    FontSize = 11, Margin = new Thickness(0, 4, 0, 0) },
                },
            },
        };
        _canvas.Children.Add(_lens);
        Content = new Grid { Children = { background, _canvas } };

        SourceInitialized += (_, _) => Place();
        Loaded += (_, _) => { Place(); Update(Mouse.GetPosition(this)); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Place));
        MouseMove += (_, e) => Update(e.GetPosition(this));
        MouseLeftButtonDown += (_, e) =>
        {
            var s = PointToScreen(e.GetPosition(this));
            _finish(_shot.ColorAt((int)Math.Floor(s.X), (int)Math.Floor(s.Y)));
        };
        MouseRightButtonDown += (_, _) => _finish(null);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) _finish(null); };
    }

    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) NativeMethods.MoveWindowPhysical(hwnd, Monitor.Bounds);
    }

    private void Update(Point p)
    {
        var s = PointToScreen(p);
        int sx = (int)Math.Floor(s.X), sy = (int)Math.Floor(s.Y);
        var c = _shot.ColorAt(sx, sy);
        _swatch.Background = new SolidColorBrush(c);
        _hex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        int half = LensPixels / 2;
        int x = Math.Clamp(sx - _shot.Bounds.X - half, 0, _shot.Bounds.Width - LensPixels);
        int y = Math.Clamp(sy - _shot.Bounds.Y - half, 0, _shot.Bounds.Height - LensPixels);
        _lensImage.Source = new CroppedBitmap(_shot.Image, new Int32Rect(x, y, LensPixels, LensPixels));

        // lens next to the cursor, flipped near the screen edges
        _lens.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _lens.DesiredSize;
        double lx = p.X + 24, ly = p.Y + 24;
        if (lx + size.Width > ActualWidth - 4) lx = p.X - 24 - size.Width;
        if (ly + size.Height > ActualHeight - 4) ly = p.Y - 24 - size.Height;
        Canvas.SetLeft(_lens, lx);
        Canvas.SetTop(_lens, ly);
    }
}
