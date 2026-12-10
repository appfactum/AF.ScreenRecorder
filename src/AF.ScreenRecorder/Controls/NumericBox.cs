using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace AF.ScreenRecorder.Controls;

/// <summary>Numeric input with spin buttons, mouse wheel and arrow-key support.</summary>
[TemplatePart(Name = "PART_Text", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Up", Type = typeof(RepeatButton))]
[TemplatePart(Name = "PART_Down", Type = typeof(RepeatButton))]
public sealed class NumericBox : Control
{
    private TextBox? _text;

    static NumericBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(NumericBox), new FrameworkPropertyMetadata(typeof(NumericBox)));
    }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(NumericBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((NumericBox)d).UpdateText(), CoerceValue));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(NumericBox),
        new PropertyMetadata(double.MinValue, (d, _) => d.CoerceValue(ValueProperty)));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(NumericBox),
        new PropertyMetadata(double.MaxValue, (d, _) => d.CoerceValue(ValueProperty)));

    public static readonly DependencyProperty IncrementProperty = DependencyProperty.Register(nameof(Increment), typeof(double), typeof(NumericBox),
        new PropertyMetadata(1.0));

    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(nameof(Decimals), typeof(int), typeof(NumericBox),
        new PropertyMetadata(0, (d, _) => ((NumericBox)d).UpdateText()));

    public static readonly DependencyProperty SuffixProperty = DependencyProperty.Register(nameof(Suffix), typeof(string), typeof(NumericBox),
        new PropertyMetadata("", (d, _) => ((NumericBox)d).UpdateText()));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Increment { get => (double)GetValue(IncrementProperty); set => SetValue(IncrementProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    public string Suffix { get => (string)GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }

    private static object CoerceValue(DependencyObject d, object value)
    {
        var nb = (NumericBox)d;
        double v = (double)value;
        if (double.IsNaN(v)) v = 0;
        if (nb.Maximum >= nb.Minimum) v = Math.Clamp(v, nb.Minimum, nb.Maximum);
        return v;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_text != null)
        {
            _text.LostKeyboardFocus -= OnTextLostFocus;
            _text.PreviewKeyDown -= OnTextKeyDown;
            _text.GotKeyboardFocus -= OnTextGotFocus;
        }
        _text = GetTemplateChild("PART_Text") as TextBox;
        if (_text != null)
        {
            _text.LostKeyboardFocus += OnTextLostFocus;
            _text.PreviewKeyDown += OnTextKeyDown;
            _text.GotKeyboardFocus += OnTextGotFocus;
        }
        if (GetTemplateChild("PART_Up") is RepeatButton up) up.Click += (_, _) => Step(+1);
        if (GetTemplateChild("PART_Down") is RepeatButton down) down.Click += (_, _) => Step(-1);
        UpdateText();
    }

    private void OnTextGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_text == null) return;
        _text.Text = Value.ToString("0." + new string('#', Math.Max(1, Decimals)), CultureInfo.InvariantCulture);
        _text.SelectAll();
    }

    private void Step(int direction)
    {
        double inc = Increment;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) inc *= 10;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) inc /= 10;
        Value = Math.Round(Value + direction * inc, Math.Max(Decimals, 3));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsKeyboardFocusWithin) return; // don't hijack scrolling of the panel
        Step(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void OnTextKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter: Commit(); _text?.SelectAll(); e.Handled = true; break;
            case Key.Up: Commit(); Step(1); OnTextGotFocus(this, null!); e.Handled = true; break;
            case Key.Down: Commit(); Step(-1); OnTextGotFocus(this, null!); e.Handled = true; break;
            case Key.Escape: UpdateText(); e.Handled = true; break;
        }
    }

    private void OnTextLostFocus(object sender, KeyboardFocusChangedEventArgs e) { Commit(); UpdateText(); }

    private void Commit()
    {
        if (_text == null) return;
        var s = _text.Text.Trim();
        if (Suffix.Length > 0 && s.EndsWith(Suffix.Trim(), StringComparison.OrdinalIgnoreCase)) s = s[..^Suffix.Trim().Length];
        s = s.Replace(',', '.').Trim();
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            Value = Math.Round(v, Math.Max(Decimals, 3));
    }

    private void UpdateText()
    {
        if (_text == null || _text.IsKeyboardFocused) return;
        var fmt = Decimals > 0 ? "0." + new string('0', Decimals) : "0";
        _text.Text = Value.ToString(fmt, CultureInfo.InvariantCulture) + Suffix;
    }
}
