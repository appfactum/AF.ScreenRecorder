using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AF.ScreenRecorder.Controls;

/// <summary>
/// Shows a list entry in the user interface language: enum values are split into words
/// ("BottomCenter" → "Bottom Center") and translated, strings are translated.
/// </summary>
public sealed class TrConverter : IValueConverter, IMultiValueConverter
{
    // multi binding: [0] = the entry, [1] = the language (only there so the text updates when the language changes)
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        Convert(values.Length > 0 ? values[0] : null!, targetType, parameter, culture);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => [];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        null => "",
        Enum e => L.T(Words(e.ToString())),
        string s => L.T(s),
        _ => value.ToString() ?? "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    private static string Words(string name) => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
}

public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

public sealed class NotToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>0 … 2 ↔ 0 … 200 (%).</summary>
public sealed class PercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is double d ? Math.Round(d * 100) : 0.0;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is double d ? d / 100.0 : 0.0;
}

/// <summary>bool → one of two texts (e.g. a section header that depends on the shape kind).</summary>
public sealed class BoolTextConverter : IValueConverter
{
    public string TrueText { get; set; } = "";
    public string FalseText { get; set; } = "";
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => L.T(value is true ? TrueText : FalseText);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>ShapeKind → its 16 × 16 icon geometry.</summary>
public sealed class ShapeIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Models.ShapeKind k ? System.Windows.Media.Geometry.Parse(Models.ShapeCatalog.Get(k).Icon) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Seconds → "m:ss.ff".</summary>
public sealed class TimecodeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double s = value is double d ? d : 0;
        var ts = TimeSpan.FromSeconds(Math.Max(0, s));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss\.ff") : ts.ToString(@"m\:ss\.ff");
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>value == parameter → true (radio buttons for a value); checked → the parameter as int.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(System.Convert.ToString(value, CultureInfo.InvariantCulture), System.Convert.ToString(parameter, CultureInfo.InvariantCulture));

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && int.TryParse(System.Convert.ToString(parameter, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
            ? i : Binding.DoNothing;
}
