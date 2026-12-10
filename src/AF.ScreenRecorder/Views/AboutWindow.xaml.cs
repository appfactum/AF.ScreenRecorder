using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace AF.ScreenRecorder.Views;

/// <summary>
/// "About" dialog: artwork on the left, title and a credits text on the right that scrolls slowly
/// from bottom to top and starts again from the bottom once it has left the top edge.
/// </summary>
public partial class AboutWindow : Window
{
    /// <summary>Scroll speed in device-independent units per second (same visual speed on every DPI).</summary>
    private const double Speed = 24;

    private Storyboard? _scroll;

    public AboutWindow()
    {
        InitializeComponent();
        SubtitleText.Text = L.F("{0}  ·  Version {1}", AppInfo.ShortName, AppInfo.Version);
        CopyrightText.Text = $"© {DateTime.Now.Year} Heiko Mueller, Softwaredevelopment";
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => StartScroll(firstRun: true)), System.Windows.Threading.DispatcherPriority.Loaded);
        // Esc closes via the Close button (IsCancel)
        Closed += (_, _) => _scroll?.Stop(this);
    }

    private void StartScroll(bool firstRun)
    {
        double width = ScrollViewport.ActualWidth;
        double viewport = ScrollViewport.ActualHeight;
        if (width <= 0 || viewport <= 0) return;

        // the text column is as wide as the visible area, minus a comfortable side margin
        Credits.Width = Math.Max(100, width - 48);
        Canvas.SetLeft(Credits, (width - Credits.Width) / 2);
        Credits.Measure(new Size(Credits.Width, double.PositiveInfinity));
        double content = Credits.DesiredSize.Height;

        // first run: start a little above the bottom so the window is not empty when it opens;
        // afterwards every loop starts completely below the visible area
        double from = firstRun ? viewport * 0.42 : viewport;
        double to = -content;
        var anim = new DoubleAnimation(from, to, TimeSpan.FromSeconds((from - to) / Speed));
        Storyboard.SetTarget(anim, Credits);
        Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.Y)"));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        if (firstRun) sb.Completed += (_, _) => StartScroll(firstRun: false);
        else sb.RepeatBehavior = RepeatBehavior.Forever;

        _scroll?.Stop(this);
        _scroll = sb;
        sb.Begin(this, isControllable: true);
        if (ScrollViewport.IsMouseOver) sb.Pause(this);
    }

    private void ScrollViewport_MouseEnter(object sender, MouseEventArgs e) => _scroll?.Pause(this);
    private void ScrollViewport_MouseLeave(object sender, MouseEventArgs e) => _scroll?.Resume(this);

    private void Drag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Ffmpeg_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://ffmpeg.org") { UseShellExecute = true }); }
        catch { /* no browser available */ }
    }
}
