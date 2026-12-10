using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Controls;

/// <summary>Content of a SuperToolTip: caption, description, tip and an optional shortcut.</summary>
public sealed class SuperTipData : ObservableObject
{
    private string _caption = "", _description = "", _tip = "", _shortcut = "";

    public string Caption { get => _caption; set => Set(ref _caption, value ?? ""); }
    public string Description { get => _description; set => Set(ref _description, value ?? ""); }
    public string Tip { get => _tip; set { if (Set(ref _tip, value ?? "")) Raise(nameof(HasTip)); } }
    public string Shortcut { get => _shortcut; set { if (Set(ref _shortcut, value ?? "")) Raise(nameof(HasShortcut)); } }
    public bool HasTip => Tip.Length > 0;
    public bool HasShortcut => Shortcut.Length > 0;
}

/// <summary>
/// Attached properties that give any control a rich tooltip:
/// <code>&lt;Button st:Super.Caption="Split" st:Super.Description="…" st:Super.Tip="…" st:Super.Shortcut="S"/&gt;</code>
/// </summary>
public static class Super
{
    public static readonly DependencyProperty CaptionProperty = Register("Caption");
    public static readonly DependencyProperty DescriptionProperty = Register("Description");
    public static readonly DependencyProperty TipProperty = Register("Tip");
    public static readonly DependencyProperty ShortcutProperty = Register("Shortcut");

    private static readonly DependencyProperty DataProperty =
        DependencyProperty.RegisterAttached("Data", typeof(SuperTipData), typeof(Super));

    private static DependencyProperty Register(string name) =>
        DependencyProperty.RegisterAttached(name, typeof(string), typeof(Super), new PropertyMetadata(null, OnChanged));

    public static string GetCaption(DependencyObject d) => (string)d.GetValue(CaptionProperty);
    public static void SetCaption(DependencyObject d, string v) => d.SetValue(CaptionProperty, v);
    public static string GetDescription(DependencyObject d) => (string)d.GetValue(DescriptionProperty);
    public static void SetDescription(DependencyObject d, string v) => d.SetValue(DescriptionProperty, v);
    public static string GetTip(DependencyObject d) => (string)d.GetValue(TipProperty);
    public static void SetTip(DependencyObject d, string v) => d.SetValue(TipProperty, v);
    public static string GetShortcut(DependencyObject d) => (string)d.GetValue(ShortcutProperty);
    public static void SetShortcut(DependencyObject d, string v) => d.SetValue(ShortcutProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;

        if (fe.GetValue(DataProperty) is not SuperTipData data)
        {
            data = new SuperTipData();
            fe.SetValue(DataProperty, data);
            var tt = new ToolTip { Content = data };
            if (Application.Current?.TryFindResource("SuperToolTipStyle") is Style style) tt.Style = style;
            fe.ToolTip = tt;
            ToolTipService.SetInitialShowDelay(fe, 550);
            ToolTipService.SetBetweenShowDelay(fe, 150);
            ToolTipService.SetShowDuration(fe, 30000);
            ToolTipService.SetShowOnDisabled(fe, true);
            ToolTipService.SetPlacement(fe, PlacementMode.Bottom);
            ToolTipService.SetVerticalOffset(fe, 6);
        }

        data.Caption = GetCaption(fe) ?? "";
        data.Description = GetDescription(fe) ?? "";
        data.Tip = GetTip(fe) ?? "";
        data.Shortcut = GetShortcut(fe) ?? "";
    }
}
