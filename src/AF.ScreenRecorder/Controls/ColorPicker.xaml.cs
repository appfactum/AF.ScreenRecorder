using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Controls;

/// <summary>Colour picker with preset palette, opacity slider and hex input. Value is "#AARRGGBB".</summary>
public partial class ColorPicker : UserControl
{
    private static readonly string[] Presets =
    [
        "#FFFFFFFF", "#FFE7E9EE", "#FF9AA1AE", "#FF4A505C", "#FF23272F", "#FF000000", "#FF1E2230", "#FF0B1F3A",
        "#FFFF4D5E", "#FFFF8A3D", "#FFF2A93B", "#FFFFD84D", "#FF7CD65A", "#FF2FBF9F", "#FF3CC8E6", "#FF4F8CFF",
        "#FF7A5CFF", "#FFB45CFF", "#FFFF5CB8", "#FF8B1E2D", "#FF14532D", "#FF0E4A5C", "#FF1E3A8A", "#FF4C1D95",
    ];

    private bool _updating;

    public static readonly DependencyProperty ColorHexProperty = DependencyProperty.Register(nameof(ColorHex), typeof(string), typeof(ColorPicker),
        new FrameworkPropertyMetadata("#FFFFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorPicker)d).Refresh()));

    public string ColorHex { get => (string)GetValue(ColorHexProperty); set => SetValue(ColorHexProperty, value); }

    public ColorPicker()
    {
        InitializeComponent();
        foreach (var hex in Presets)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new Button
            {
                Width = 22, Height = 22, Margin = new Thickness(2), Padding = new Thickness(0),
                Background = new SolidColorBrush(c), BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                ToolTip = hex[3..],
            };
            b.Click += (_, _) => SetColor(Color.FromArgb(Current.A, c.R, c.G, c.B));
            Palette.Children.Add(b);
        }
        Refresh();
    }

    private Color Current => TextBoxRenderer.ParseColor(ColorHex, Colors.White);

    private void SetColor(Color c) => ColorHex = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private void Refresh()
    {
        if (Swatch == null) return;
        _updating = true;
        var c = Current;
        Swatch.Background = new SolidColorBrush(c);
        HexLabel.Text = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        if (!HexBox.IsKeyboardFocused) HexBox.Text = HexLabel.Text;
        AlphaSlider.Value = c.A;
        AlphaLabel.Text = $"{Math.Round(c.A / 2.55)} %";
        _updating = false;
    }

    private void AlphaSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        var c = Current;
        SetColor(Color.FromArgb((byte)Math.Round(e.NewValue), c.R, c.G, c.B));
    }

    private void ApplyHex()
    {
        var s = HexBox.Text.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(s);
            SetColor(c);
        }
        catch { Refresh(); }
    }

    private void HexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyHex(); e.Handled = true; }
    }

    /// <summary>Eyedropper: closes the popup, lets the user click any pixel on screen and keeps the current opacity.</summary>
    private async void PickFromScreen_Click(object sender, RoutedEventArgs e)
    {
        Toggle.IsChecked = false;
        await Task.Delay(180); // let the popup fade out before the screen is captured
        var picked = await Views.ScreenColorPicker.PickAsync();
        Window.GetWindow(this)?.Activate();
        if (picked is not Color c) return;
        byte alpha = Current.A == 0 ? (byte)255 : Current.A; // a fully transparent colour would be invisible
        SetColor(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private void HexBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyHex();
}
