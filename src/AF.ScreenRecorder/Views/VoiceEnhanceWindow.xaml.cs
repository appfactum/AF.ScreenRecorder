using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Views;

/// <summary>
/// Modeless dialog with the sound processing of the selected voice clip. It stays in front of the editor (optionally of all
/// windows) and controls playback, so the settings can be changed while listening: the editor plays the voice live with
/// the current settings (see <see cref="LiveVoicePlayer"/>).
/// </summary>
public partial class VoiceEnhanceWindow : Window
{
    private static readonly (string Label, double Lufs)[] Targets =
    [
        ("−14 LUFS (YouTube, streaming)", -14), ("−16 LUFS (online video, podcast)", -16),
        ("−19 LUFS (quiet, mono podcast)", -19), ("−23 LUFS (TV, EBU R128)", -23),
    ];
    private const string CustomPreset = "Custom";

    private VoiceClip? _clip;
    private VoiceEnhancement? _watched;
    private bool _updating, _applyingPreset, _busy;

    /// <summary>The project the clip belongs to (for the measurements).</summary>
    public Func<Project>? ProjectProvider { get; set; }

    public event EventHandler? PlayRequested;
    public event EventHandler? BypassChanged;
    /// <summary>Any setting of the clip changed (the editor restarts the live voice).</summary>
    public event EventHandler? SettingsChanged;
    public event EventHandler<VoiceClip>? ApplyAllRequested;

    public bool IsBypass => BypassToggle.IsChecked == true;
    public VoiceClip? Clip => _clip;

    public VoiceEnhanceWindow()
    {
        InitializeComponent();
        PresetBox.ItemsSource = VoiceEnhancement.PresetNames.Append(CustomPreset).ToList();
        TargetBox.ItemsSource = Targets.Select(t => L.T(t.Label)).ToList();
        TargetBox.SelectedIndex = 1;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) => Watch(null);
        SetClip(null, "");
    }

    /// <summary>Shows the settings of this clip (null = none).</summary>
    public void SetClip(VoiceClip? clip, string info)
    {
        _clip = clip;
        ClipText.Text = clip == null ? L.T("No voice clip selected") : info;
        Refresh();
    }

    /// <summary>Updates all controls from the clip (also after undo / redo).</summary>
    public void Refresh()
    {
        _updating = true;
        try
        {
            var e = _clip?.Enhance;
            Watch(e);
            DataContext = e;
            bool hasClip = _clip != null;
            NoClipText.Visibility = hasClip ? Visibility.Collapsed : Visibility.Visible;
            ModulesScroll.Visibility = hasClip ? Visibility.Visible : Visibility.Collapsed;
            EnabledBox.IsEnabled = PresetBox.IsEnabled = ApplyAllButton.IsEnabled = hasClip;
            EnabledBox.IsChecked = e is { Enabled: true };
            Modules.IsEnabled = e is { Enabled: true };
            AutoButton.IsEnabled = NormalizeButton.IsEnabled = e is { Enabled: true } && !_busy;
            PresetBox.SelectedItem = e?.Preset ?? "Natural";
            if (hasClip && e == null) StatusLine.Text = L.T("This clip is not enhanced yet – choose a preset and tick 'Enhance this clip'.");
            else if (e is { Enabled: false }) StatusLine.Text = L.T("Enhancement is switched off for this clip – it sounds exactly as recorded.");
            else if (!_busy) StatusLine.Text = "";
        }
        finally { _updating = false; }
    }

    /// <summary>Shows a problem of the live preview in the status line.</summary>
    public void ShowError(string text) => StatusLine.Text = text;

    public void SetPlaying(bool playing)
    {
        PlayGlyph.Text = playing ? "" : "";
        PlayText.Text = playing ? L.T("Pause") : L.T("Play");
    }

    private void Watch(VoiceEnhancement? e)
    {
        if (ReferenceEquals(_watched, e)) return;
        if (_watched != null) _watched.PropertyChanged -= OnSettingChanged;
        _watched = e;
        if (e != null) e.PropertyChanged += OnSettingChanged;
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not VoiceEnhancement fx) return;
        // a manual change turns the preset into "Custom"
        if (!_applyingPreset && e.PropertyName is not (nameof(VoiceEnhancement.Preset) or nameof(VoiceEnhancement.Enabled)
                or nameof(VoiceEnhancement.Gain) or nameof(VoiceEnhancement.NoiseFloor) or nameof(VoiceEnhancement.GateThreshold)))
            fx.Preset = CustomPreset;
        if (e.PropertyName == nameof(VoiceEnhancement.Preset) && !_updating)
        {
            _updating = true;
            PresetBox.SelectedItem = fx.Preset;
            _updating = false;
        }
        if (!_applyingPreset) SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- header controls ----------------

    private void Play_Click(object sender, RoutedEventArgs e) => PlayRequested?.Invoke(this, EventArgs.Empty);

    private void Bypass_Click(object sender, RoutedEventArgs e) => BypassChanged?.Invoke(this, EventArgs.Empty);

    private void Topmost_Click(object sender, RoutedEventArgs e) => Topmost = TopmostToggle.IsChecked == true;

    private void Enabled_Click(object sender, RoutedEventArgs e)
    {
        if (_clip == null) return;
        bool on = EnabledBox.IsChecked == true;
        if (_clip.Enhance == null)
        {
            if (!on) return;
            _clip.Enhance = VoiceEnhancement.CreatePreset(PresetBox.SelectedItem as string ?? "Natural");
        }
        else _clip.Enhance.Enabled = on;
        Refresh();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _clip == null || PresetBox.SelectedItem is not string name || name == CustomPreset) return;
        var preset = VoiceEnhancement.CreatePreset(name);
        if (_clip.Enhance == null)
        {
            // choosing a preset for a clip without processing switches it on
            _clip.Enhance = preset;
        }
        else
        {
            var fx = _clip.Enhance;
            // keep what was measured for this clip: output gain and noise level
            double gain = fx.Gain;
            _applyingPreset = true;
            try
            {
                fx.CopyFrom(preset);
                fx.Gain = gain;
                fx.Enabled = true;
            }
            finally { _applyingPreset = false; }
        }
        Refresh();
        StatusLine.Text = L.F("Preset '{0}' applied. Fine-tune the modules below – or use 'Auto setup' to adapt it to this recording.", L.T(name));
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_clip?.Enhance == null) { StatusLine.Text = L.T("Switch on the enhancement for this clip first."); return; }
        ApplyAllRequested?.Invoke(this, _clip);
    }

    // ---------------- measurements ----------------

    private async void Normalize_Click(object sender, RoutedEventArgs e) => await NormalizeAsync();

    private async Task<bool> NormalizeAsync()
    {
        if (_clip?.Enhance is not { } fx || ProjectProvider?.Invoke() is not { } project) return false;
        SetBusy(true, L.T("Measuring the loudness of this clip…"));
        try
        {
            var probe = fx.Clone();
            probe.Gain = 0;
            var lufs = await VoiceAnalysis.MeasureLoudnessAsync(project, _clip, probe);
            if (lufs is not double l) { StatusLine.Text = L.T("The loudness could not be measured (the clip is silent or too short)."); return false; }
            double target = Targets[Math.Clamp(TargetBox.SelectedIndex, 0, Targets.Length - 1)].Lufs;
            fx.Gain = target - l;
            StatusLine.Text = string.Format(CultureInfo.InvariantCulture,
                L.T("Measured {0:0.0} LUFS → output gain {1:+0.0;-0.0;0} dB for {2:0} LUFS."), l, fx.Gain, target);
            return true;
        }
        catch (Exception ex) { StatusLine.Text = L.T("Measuring failed: ") + ex.Message; return false; }
        finally { SetBusy(false); }
    }

    private async void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (_clip?.Enhance is not { } fx || ProjectProvider?.Invoke() is not { } project) return;
        SetBusy(true, L.T("Measuring the background noise of this clip…"));
        string noiseInfo = "";
        try
        {
            var m = await VoiceAnalysis.MeasureNoiseAsync(project, _clip);
            if (m is { } measured)
            {
                var (noise, speech) = measured;
                fx.NoiseFloor = Math.Round(noise);
                // the gate opens a little above the noise, but always well below the speech
                fx.GateThreshold = Math.Round(Math.Min(noise + 8, speech - 18));
                if (noise > -60) fx.NoiseOn = true;
                if (noise > -50) fx.GateOn = true;
                if (noise > -42) fx.NoiseReduction = Math.Max(fx.NoiseReduction, 18);
                noiseInfo = string.Format(CultureInfo.InvariantCulture, L.T("Background noise {0:0} dB, speech {1:0} dB. "), noise, speech);
            }
        }
        catch (Exception ex) { StatusLine.Text = L.T("Measuring failed: ") + ex.Message; SetBusy(false); return; }
        SetBusy(false);
        if (await NormalizeAsync()) StatusLine.Text = noiseInfo + StatusLine.Text;
    }

    private void SetBusy(bool busy, string? text = null)
    {
        _busy = busy;
        AutoButton.IsEnabled = NormalizeButton.IsEnabled = !busy && _clip?.Enhance is { Enabled: true };
        if (text != null) StatusLine.Text = text;
        Cursor = busy ? Cursors.AppStarting : null;
    }

    // ---------------- keyboard / sliders ----------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or ComboBox) return;
        if (e.Key == Key.Space) { PlayRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; }
        else if (e.Key == Key.B)
        {
            BypassToggle.IsChecked = BypassToggle.IsChecked != true;
            BypassChanged?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }

    /// <summary>Double-click on a slider: back to its default value (stored in Tag).</summary>
    private void Slider_ResetDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider s && double.TryParse(s.Tag as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            s.Value = v;
            e.Handled = true;
        }
    }
}
