using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AF.ScreenRecorder.Native;

namespace AF.ScreenRecorder.Views;

/// <summary>
/// Click-through frame drawn just outside the recorded region. It is excluded from screen capture,
/// so it never appears in the video. Also shows the 3-2-1 countdown.
/// </summary>
public sealed class RecordingFrameWindow : Window
{
    private const int Inflate = 6; // physical pixels around the region
    private readonly Int32Rect _region;
    private readonly Rectangle _frame;
    private readonly Border _countdownBubble;
    private readonly TextBlock _countdownText;

    public RecordingFrameWindow(Int32Rect physicalRegion)
    {
        _region = physicalRegion;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = physicalRegion.X; Top = physicalRegion.Y; Width = physicalRegion.Width; Height = physicalRegion.Height;

        _frame = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x5E)),
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            SnapsToDevicePixels = true,
        };
        _countdownText = new TextBlock
        {
            FontSize = 72, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        _countdownBubble = new Border
        {
            Width = 150, Height = 150, CornerRadius = new CornerRadius(75),
            Background = new SolidColorBrush(Color.FromArgb(200, 0x1A, 0x1D, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x5E)), BorderThickness = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = _countdownText, Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
        };
        Content = new Grid { Children = { _frame, _countdownBubble } };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.MakeOverlayWindow(hwnd, clickThrough: true);
            Place(hwnd);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() => Place(new WindowInteropHelper(this).Handle)));
    }

    private void Place(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.MoveWindowPhysical(hwnd, new Int32Rect(_region.X - Inflate, _region.Y - Inflate,
            _region.Width + 2 * Inflate, _region.Height + 2 * Inflate));
    }

    public void SetPaused(bool paused) =>
        _frame.Stroke = paused ? new SolidColorBrush(Color.FromRgb(0xF2, 0xA9, 0x3B)) : new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x5E));

    public async Task CountdownAsync(int seconds)
    {
        _countdownBubble.Visibility = Visibility.Visible;
        var st = (ScaleTransform)_countdownBubble.RenderTransform;
        for (int i = seconds; i > 0; i--)
        {
            _countdownText.Text = i.ToString();
            var anim = new DoubleAnimation(1.25, 1.0, TimeSpan.FromMilliseconds(350)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            await Task.Delay(1000);
        }
        _countdownBubble.Visibility = Visibility.Collapsed;
        // give the compositor a moment so the bubble is gone before the first frame is grabbed
        await Task.Delay(120);
    }
}
