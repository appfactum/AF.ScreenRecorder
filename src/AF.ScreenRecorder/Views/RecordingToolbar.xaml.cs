using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AF.ScreenRecorder.Native;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Views;

/// <summary>Floating control bar during a recording (hidden from the capture itself).</summary>
public partial class RecordingToolbar : Window
{
    private const int HotkeyPause = 0x5201, HotkeyStop = 0x5202, HotkeyMarker = 0x5203;
    private readonly ScreenCapture _recorder;
    private readonly RecordingFrameWindow _frame;
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private HwndSource? _source;
    private bool _busy;
    private bool _recording;

    /// <summary>true = keep recording, false = discarded.</summary>
    public Task<bool> Completion => _done.Task;

    public RecordingToolbar(ScreenCapture recorder, RecordingFrameWindow frame)
    {
        _recorder = recorder;
        _frame = frame;
        InitializeComponent();
        _timer.Tick += (_, _) => { UpdateTime(); UpdateMeters(); };
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => PlaceNextToRegion();
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (_source != null)
            {
                NativeMethods.UnregisterHotKey(_source.Handle, HotkeyPause);
                NativeMethods.UnregisterHotKey(_source.Handle, HotkeyStop);
                NativeMethods.UnregisterHotKey(_source.Handle, HotkeyMarker);
                _source.RemoveHook(WndProc);
            }
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.ExcludeFromCapture(hwnd);
        _recorder.ExcludedWindow = hwnd; // clicks on this bar get no click effect
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
        const uint mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT;
        NativeMethods.RegisterHotKey(hwnd, HotkeyPause, mods, (uint)KeyInterop.VirtualKeyFromKey(Key.F9));
        NativeMethods.RegisterHotKey(hwnd, HotkeyStop, mods, (uint)KeyInterop.VirtualKeyFromKey(Key.F10));
        NativeMethods.RegisterHotKey(hwnd, HotkeyMarker, mods, (uint)KeyInterop.VirtualKeyFromKey(Key.F8));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyPause && PauseButton.IsEnabled) Pause_Click(this, new RoutedEventArgs());
            if (id == HotkeyStop && StopButton.IsEnabled) Stop_Click(this, new RoutedEventArgs());
            if (id == HotkeyMarker && MarkerButton.IsEnabled) Marker_Click(this, new RoutedEventArgs());
            handled = true;
        }
        return IntPtr.Zero;
    }

    private int _markers;

    /// <summary>Sets a chapter marker at this moment of the recording.</summary>
    private void Marker_Click(object sender, RoutedEventArgs e)
    {
        if (!_recorder.AddMarker()) return;
        _markers++;
        MarkerCount.Text = _markers.ToString();
        MarkerCount.Visibility = Visibility.Visible;
    }

    /// <summary>Puts the bar below the region, above it, or inside it – whatever fits on that monitor.</summary>
    private void PlaceNextToRegion()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!NativeMethods.GetWindowRect(hwnd, out var me)) return;
        var r = _recorder.Region;
        int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        var monitors = NativeMethods.GetMonitors();
        var mon = monitors.FirstOrDefault(m => cx >= m.Bounds.X && cx < m.Bounds.X + m.Bounds.Width && cy >= m.Bounds.Y && cy < m.Bounds.Y + m.Bounds.Height)
                  ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        var wa = mon.WorkArea;
        int w = me.Width, h = me.Height;
        int x = Math.Clamp(cx - w / 2, wa.X, Math.Max(wa.X, wa.X + wa.Width - w));
        int y = r.Y + r.Height + 8;
        if (y + h > wa.Y + wa.Height) y = r.Y - h - 8;
        if (y < wa.Y) y = r.Y + r.Height - h - 24;
        y = Math.Clamp(y, wa.Y, Math.Max(wa.Y, wa.Y + wa.Height - h));
        NativeMethods.MoveWindowPhysical(hwnd, x, y);
    }

    /// <summary>Called after the countdown, when FFmpeg is really capturing.</summary>
    public void OnRecordingStarted()
    {
        _recording = true;
        PauseButton.IsEnabled = StopButton.IsEnabled = MarkerButton.IsEnabled = true;
        StateText.Text = L.T("Recording");
        _timer.Start();
        BlinkDot(true);
        UpdateTime();
    }

    private void UpdateMeters()
    {
        // panels appear once a source is active and stay (no layout jumps while paused)
        if (_recorder.HasSystemAudio) SysMeterPanel.Visibility = Visibility.Visible;
        if (_recorder.HasMicrophone) MicMeterPanel.Visibility = Visibility.Visible;
        if (_recorder.HasCamera) CameraBadge.Visibility = Visibility.Visible;
        SysMeter.Height = 24 * Math.Sqrt(_recorder.SystemLevel); // sqrt ≈ perceived loudness
        MicMeter.Height = 24 * Math.Sqrt(_recorder.MicLevel);
    }

    private void UpdateTime()
    {
        var t = _recorder.Elapsed;
        TimeText.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    private void BlinkDot(bool on)
    {
        if (on)
        {
            var a = new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Dot.BeginAnimation(OpacityProperty, a);
        }
        else
        {
            Dot.BeginAnimation(OpacityProperty, null);
            Dot.Opacity = 0.5;
        }
    }

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (_recording)
            {
                await _recorder.StopSegmentAsync();
                _recording = false;
                StateText.Text = L.T("Paused");
                PauseGlyph.Text = "\uE768"; // play
                Super_SetPausedTip(true);
                BlinkDot(false);
                _frame.SetPaused(true);
            }
            else
            {
                await _recorder.StartSegmentAsync();
                _recording = true;
                StateText.Text = L.T("Recording");
                PauseGlyph.Text = "\uE769"; // pause
                Super_SetPausedTip(false);
                BlinkDot(true);
                _frame.SetPaused(false);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private void Super_SetPausedTip(bool paused) =>
        Controls.Super.SetCaption(PauseButton, paused ? L.T("Resume Recording") : L.T("Pause Recording"));

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        StateText.Text = L.T("Finishing…");
        PauseButton.IsEnabled = StopButton.IsEnabled = DiscardButton.IsEnabled = false;
        _timer.Stop();
        await _recorder.StopSegmentAsync();
        _done.TrySetResult(true);
    }

    private async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_recorder.Segments.Count > 0 &&
            MessageBox.Show(this, L.T("Discard everything recorded in this session?"), L.T("Discard Recording"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _busy = true;
        _timer.Stop();
        await _recorder.DiscardAsync();
        _done.TrySetResult(false);
    }

    /// <summary>Allows the controller to abort during the countdown.</summary>
    public bool IsDiscarded => _done.Task.IsCompleted && !_done.Task.Result;
}
