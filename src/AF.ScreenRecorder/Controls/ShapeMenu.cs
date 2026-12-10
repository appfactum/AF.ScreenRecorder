using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Controls;

/// <summary>Builds the shape picker (toolbar drop-down, timeline context menu) with icons and SuperToolTips.</summary>
public static class ShapeMenu
{
    public static FrameworkElement Icon(ShapeInfo info, double size = 16)
    {
        var brush = (Brush?)Application.Current?.TryFindResource("TextBrush") ?? Brushes.White;
        var path = new Path
        {
            Data = Geometry.Parse(info.Icon),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        if (info.IconFilled)
        {
            path.Fill = new SolidColorBrush(Color.FromArgb(150, 0x98, 0xA0, 0xAE));
            ((Geometry)path.Data).Freeze();
        }
        else path.Stroke = brush;
        return path;
    }

    public static IEnumerable<MenuItem> Items(Action<ShapeKind> pick)
    {
        foreach (var info in ShapeCatalog.All)
        {
            var kind = info.Kind;
            var mi = new MenuItem
            {
                Header = info.DisplayName,
                Icon = Icon(info),
                InputGestureText = info.Shortcut.Length > 0 ? "Alt+" + info.Shortcut : "",
            };
            Super.SetCaption(mi, info.DisplayName);
            Super.SetDescription(mi, info.DisplayDescription + L.T(" After choosing, drag in the preview to draw it."));
            Super.SetTip(mi, info.DisplayTip);
            ToolTipService.SetPlacement(mi, System.Windows.Controls.Primitives.PlacementMode.Right);
            mi.Click += (_, _) => pick(kind);
            yield return mi;
        }
    }

    public static ContextMenu Menu(UIElement target, Action<ShapeKind> pick)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        foreach (var mi in Items(pick)) menu.Items.Add(mi);
        return menu;
    }
}
