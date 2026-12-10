using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Controls;

/// <summary>3 × 3 grid to choose where the text sits inside its box.</summary>
public sealed class AlignmentPicker : UniformGrid
{
    private readonly ToggleButton[] _buttons = new ToggleButton[9];

    public static readonly DependencyProperty HAlignProperty = DependencyProperty.Register(nameof(HAlign), typeof(TextHAlign), typeof(AlignmentPicker),
        new FrameworkPropertyMetadata(TextHAlign.Center, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((AlignmentPicker)d).Sync()));

    public static readonly DependencyProperty VAlignProperty = DependencyProperty.Register(nameof(VAlign), typeof(TextVAlign), typeof(AlignmentPicker),
        new FrameworkPropertyMetadata(TextVAlign.Center, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((AlignmentPicker)d).Sync()));

    public TextHAlign HAlign { get => (TextHAlign)GetValue(HAlignProperty); set => SetValue(HAlignProperty, value); }
    public TextVAlign VAlign { get => (TextVAlign)GetValue(VAlignProperty); set => SetValue(VAlignProperty, value); }

    private static readonly string[] VNames = ["Top", "Middle", "Bottom"];

    private void Retext()
    {
        for (int i = 0; i < _buttons.Length; i++)
            if (_buttons[i] is { } b) SetTexts(b, i / 3, i % 3);
    }

    /// <summary>Tooltip of one of the nine buttons, in the current language.</summary>
    private static void SetTexts(DependencyObject b, int v, int h)
    {
        string place = $"{VNames[v]} {HNames[h]}";
        Super.SetCaption(b, L.T(place));
        Super.SetDescription(b, L.F("Places the text at the position “{0}” in the box. The font size is still chosen automatically so the text always fits.", L.T(place)));
    }
    private static readonly string[] HNames = ["left", "center", "right"];

    public AlignmentPicker()
    {
        Rows = 3;
        Columns = 3;
        // tooltips follow the user interface language while the picker is shown
        Loaded += (_, _) => { L.LanguageChanged -= Retext; L.LanguageChanged += Retext; };
        Unloaded += (_, _) => L.LanguageChanged -= Retext;
        Width = 108;
        Height = 84;
        HorizontalAlignment = HorizontalAlignment.Left;
        var lineBrush = (Brush?)Application.Current?.TryFindResource("TextBrush") ?? Brushes.White;

        for (int v = 0; v < 3; v++)
            for (int h = 0; h < 3; h++)
            {
                var ha = (TextHAlign)h;
                var va = (TextVAlign)v;
                var hAlign = h == 0 ? HorizontalAlignment.Left : h == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                var vAlign = v == 0 ? VerticalAlignment.Top : v == 1 ? VerticalAlignment.Center : VerticalAlignment.Bottom;

                // two little "text lines" show the alignment
                var glyph = new StackPanel { HorizontalAlignment = hAlign, VerticalAlignment = vAlign, Margin = new Thickness(5, 4, 5, 4) };
                glyph.Children.Add(new Rectangle { Width = 14, Height = 2.5, Fill = lineBrush, RadiusX = 1, RadiusY = 1, HorizontalAlignment = hAlign });
                glyph.Children.Add(new Rectangle { Width = 9, Height = 2.5, Fill = lineBrush, RadiusX = 1, RadiusY = 1, Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = hAlign });

                var b = new ToggleButton
                {
                    Margin = new Thickness(1.5),
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch,
                    Content = new Grid { Children = { glyph } },
                };
                SetTexts(b, v, h);
                b.Click += (_, _) => { HAlign = ha; VAlign = va; Sync(); };
                _buttons[v * 3 + h] = b;
                Children.Add(b);
            }
        Sync();
    }

    private void Sync()
    {
        for (int i = 0; i < 9; i++)
            _buttons[i].IsChecked = i == (int)VAlign * 3 + (int)HAlign;
    }
}
