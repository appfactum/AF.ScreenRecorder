using System.Text.Json.Serialization;

namespace AF.ScreenRecorder.Models;

public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    DoubleArrow,
    /// <summary>Dims the whole video except a rectangular area.</summary>
    Spotlight,
    /// <summary>Dims the whole video except an elliptical area.</summary>
    SpotlightEllipse,
    /// <summary>Blurs the area (passwords, e-mail addresses, customer data).</summary>
    Blur,
    /// <summary>Pixelates the area.</summary>
    Pixelate,
    /// <summary>A picture (logo, screenshot …) from a PNG / JPG file.</summary>
    Image,
}

public enum ShapeLineStyle { Solid, Dashed, Dotted }

public sealed record ShapeInfo(ShapeKind Kind, string Name, string Description, string Tip, string Icon, bool IconFilled, string Shortcut)
{
    // texts follow the user interface language (the catalog keeps the English originals)
    public string DisplayName => L.T(Name);
    public string DisplayDescription => L.T(Description);
    public string DisplayTip => L.T(Tip);
}

public static class ShapeCatalog
{
    /// <summary>Icons are 16 × 16 path geometries (drawn in XAML).</summary>
    public static IReadOnlyList<ShapeInfo> All { get; } = new List<ShapeInfo>
    {
        new(ShapeKind.Rectangle, "Rectangle",
            "Frames an area of the screen – outlined or filled, with optional rounded corners.",
            "A filled rectangle with low opacity works like a highlighter pen.",
            "M2,3.5 H14 V12.5 H2 Z", false, "1"),
        new(ShapeKind.Ellipse, "Ellipse",
            "Circles a button, an icon or any other detail. Can be outlined or filled.",
            "Hold Shift while drawing to get a perfect circle.",
            "M8,3 C11.9,3 14.5,5.2 14.5,8 C14.5,10.8 11.9,13 8,13 C4.1,13 1.5,10.8 1.5,8 C1.5,5.2 4.1,3 8,3 Z", false, "2"),
        new(ShapeKind.Line, "Line",
            "A straight line, e.g. to underline something or to connect two areas.",
            "Hold Shift while drawing to snap to 45° steps.",
            "M2.5,13.5 L13.5,2.5", false, "3"),
        new(ShapeKind.Arrow, "Arrow",
            "Points the viewer to exactly the place that matters. Drawn from the start point to the tip.",
            "Draw from where the viewer is looking now towards the target – the tip is where you release the mouse.",
            "M2.5,13.5 L13,3 M7,2.5 H13.5 V9", false, "4"),
        new(ShapeKind.DoubleArrow, "Double Arrow",
            "An arrow with tips at both ends – shows a distance, a range or a connection in both directions.",
            "Hold Shift while drawing to snap to 45° steps.",
            "M3,13 L13,3 M7,2.5 H13.5 V9 M2.5,7 V13.5 H9", false, "5"),
        new(ShapeKind.Spotlight, "Spotlight (Rectangle)",
            "Darkens the whole video except a rectangular area, so all attention goes to that spot.",
            "Lower the opacity of the dim color for a subtle effect.",
            "M1,1 H15 V15 H1 Z M4,4.5 V11.5 H12 V4.5 Z", true, "6"),
        new(ShapeKind.SpotlightEllipse, "Spotlight (Ellipse)",
            "Darkens the whole video except an elliptical area – like a stage spotlight.",
            "Combine with a short fade-in for a smooth 'look here' moment.",
            "M1,1 H15 V15 H1 Z M8,4 C10.8,4 12.5,5.8 12.5,8 C12.5,10.2 10.8,12 8,12 C5.2,12 3.5,10.2 3.5,8 C3.5,5.8 5.2,4 8,4 Z", true, "7"),
        new(ShapeKind.Blur, "Blur",
            "Makes an area unreadable: passwords, e-mail addresses, names, customer data, tokens – everything viewers must not see.",
            "Make the area a little larger than the text – and check the whole duration, in case the content scrolls.",
            "M2,3 H14 V13 H2 Z M4,6 H12 M4,8 H12 M4,10 H12", false, "8"),
        new(ShapeKind.Pixelate, "Pixelate",
            "Covers an area with large pixels – the classic way to hide sensitive data.",
            "Higher strength = bigger pixels. Blur looks softer, pixelate more obvious.",
            "M2,2 H6 V6 H2 Z M6,6 H10 V10 H6 Z M10,2 H14 V6 H10 Z M2,10 H6 V14 H2 Z M10,10 H14 V14 H10 Z", true, "9"),
        new(ShapeKind.Image, "Image / Logo",
            "Shows a picture (PNG, JPG) – your logo, a screenshot, a product photo. PNG transparency is kept.",
            "The brand kit can insert your logo as a watermark for the whole video.",
            "M2,3 H14 V13 H2 Z M3,12 L6.5,8 L9,10.5 L11,8.5 L13,12 Z M10.5,5.5 A1,1 0 1 1 10.49,5.5 Z", false, "0"),
    };

    public static ShapeInfo Get(ShapeKind kind) => All.First(s => s.Kind == kind);

    public static ShapeLineStyle[] LineStyles { get; } = Enum.GetValues<ShapeLineStyle>();
}

/// <summary>
/// A geometric figure shown on top of the video for a while (a clip on the shape track).
/// Geometry is stored as two points in output-video pixels: for lines/arrows the start and end point,
/// for all other kinds two opposite corners of the bounding box.
/// </summary>
public sealed class ShapeClip : ObservableObject
{
    private ShapeKind _kind = ShapeKind.Rectangle;
    private double _start, _duration = 3;
    private double _x1 = 100, _y1 = 100, _x2 = 400, _y2 = 260;
    private string _strokeColor = "#FFFF3B4E";
    private double _strokeThickness = 6;
    private bool _isFilled;
    private string _fillColor = "#40FF3B4E";
    private ShapeLineStyle _lineStyle = ShapeLineStyle.Solid;
    private double _cornerRadius = 8;
    private bool _shadow = true;
    private double _fadeIn = 0.2, _fadeOut = 0.2;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public ShapeKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            Raise(nameof(IsLine)); Raise(nameof(IsBox)); Raise(nameof(IsSpotlight));
            Raise(nameof(SupportsFill)); Raise(nameof(SupportsCorners)); Raise(nameof(KindName));
            Raise(nameof(IsCensor)); Raise(nameof(IsImage)); Raise(nameof(IsDrawn));
        }
    }

    public double Start { get => _start; set { if (Set(ref _start, Math.Round(Math.Max(0, value), 3))) Raise(nameof(End)); } }
    public double Duration { get => _duration; set { if (Set(ref _duration, Math.Round(Math.Max(0.1, value), 3))) Raise(nameof(End)); } }
    [JsonIgnore] public double End => Start + Duration;

    public double X1 { get => _x1; set { if (Set(ref _x1, Math.Round(value))) RaiseGeometry(); } }
    public double Y1 { get => _y1; set { if (Set(ref _y1, Math.Round(value))) RaiseGeometry(); } }
    public double X2 { get => _x2; set { if (Set(ref _x2, Math.Round(value))) RaiseGeometry(); } }
    public double Y2 { get => _y2; set { if (Set(ref _y2, Math.Round(value))) RaiseGeometry(); } }

    /// <summary>#AARRGGBB – outline / line / arrow colour.</summary>
    public string StrokeColor { get => _strokeColor; set => Set(ref _strokeColor, value); }
    /// <summary>0 = no outline (only for fillable shapes).</summary>
    public double StrokeThickness { get => _strokeThickness; set => Set(ref _strokeThickness, Math.Clamp(value, 0, 80)); }
    public bool IsFilled { get => _isFilled; set => Set(ref _isFilled, value); }
    /// <summary>#AARRGGBB – fill colour; for spotlights the colour of the darkened area.</summary>
    public string FillColor { get => _fillColor; set => Set(ref _fillColor, value); }
    public ShapeLineStyle LineStyle { get => _lineStyle; set => Set(ref _lineStyle, value); }
    public double CornerRadius { get => _cornerRadius; set => Set(ref _cornerRadius, Math.Clamp(value, 0, 2000)); }
    public bool Shadow { get => _shadow; set => Set(ref _shadow, value); }
    public double FadeIn { get => _fadeIn; set => Set(ref _fadeIn, Math.Max(0, value)); }
    public double FadeOut { get => _fadeOut; set => Set(ref _fadeOut, Math.Max(0, value)); }

    private double _censorStrength = 5;
    /// <summary>1 … 10: blur radius / pixel size of Blur and Pixelate.</summary>
    public double CensorStrength { get => _censorStrength; set => Set(ref _censorStrength, Math.Round(Math.Clamp(value, 1, 10), 1)); }

    private string? _imagePath;
    /// <summary>Picture file of an Image shape.</summary>
    public string? ImagePath { get => _imagePath; set => Set(ref _imagePath, value); }

    private double _opacity = 1;
    /// <summary>Opacity of an Image shape (e.g. a subtle logo watermark).</summary>
    public double Opacity { get => _opacity; set { if (Set(ref _opacity, Math.Round(Math.Clamp(value, 0.05, 1), 2))) Raise(nameof(OpacityPercent)); } }

    [JsonIgnore] public double OpacityPercent { get => Math.Round(Opacity * 100); set => Opacity = value / 100; }

    // ---------------- convenience (not persisted) ----------------

    /// <summary>Blur / pixelate: rendered by FFmpeg from the video below, not drawn.</summary>
    [JsonIgnore] public bool IsCensor => Kind is ShapeKind.Blur or ShapeKind.Pixelate;
    [JsonIgnore] public bool IsImage => Kind == ShapeKind.Image;
    /// <summary>Shapes with outline / fill settings.</summary>
    [JsonIgnore] public bool IsDrawn => !IsCensor && !IsImage;

    [JsonIgnore] public bool IsLine => Kind is ShapeKind.Line or ShapeKind.Arrow or ShapeKind.DoubleArrow;
    [JsonIgnore] public bool IsBox => !IsLine;
    [JsonIgnore] public bool IsSpotlight => Kind is ShapeKind.Spotlight or ShapeKind.SpotlightEllipse;
    [JsonIgnore] public bool SupportsFill => Kind is ShapeKind.Rectangle or ShapeKind.Ellipse;
    [JsonIgnore] public bool SupportsCorners => Kind is ShapeKind.Rectangle or ShapeKind.Spotlight;
    [JsonIgnore] public string KindName => ShapeCatalog.Get(Kind).DisplayName;

    /// <summary>Normalised bounding box (box shapes) – setters move / resize while keeping the other edges.</summary>
    [JsonIgnore]
    public double X
    {
        get => Math.Min(X1, X2);
        set { double d = value - X; _x1 += d; _x2 += d; RaiseGeometry(true); }
    }

    [JsonIgnore]
    public double Y
    {
        get => Math.Min(Y1, Y2);
        set { double d = value - Y; _y1 += d; _y2 += d; RaiseGeometry(true); }
    }

    [JsonIgnore]
    public double Width
    {
        get => Math.Abs(X2 - X1);
        set { double w = Math.Max(1, value); if (X1 <= X2) X2 = X1 + w; else X1 = X2 + w; }
    }

    [JsonIgnore]
    public double Height
    {
        get => Math.Abs(Y2 - Y1);
        set { double h = Math.Max(1, value); if (Y1 <= Y2) Y2 = Y1 + h; else Y1 = Y2 + h; }
    }

    [JsonIgnore] public double Length => Math.Round(Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1)));

    /// <summary>Sets all four coordinates at once (one undo step, one redraw).</summary>
    public void SetPoints(double x1, double y1, double x2, double y2)
    {
        _x1 = Math.Round(x1); _y1 = Math.Round(y1); _x2 = Math.Round(x2); _y2 = Math.Round(y2);
        RaiseGeometry(true);
    }

    private void RaiseGeometry(bool rawFields = false)
    {
        if (rawFields)
        {
            _x1 = Math.Round(_x1); _y1 = Math.Round(_y1); _x2 = Math.Round(_x2); _y2 = Math.Round(_y2);
            Raise(nameof(X1)); Raise(nameof(Y1)); Raise(nameof(X2)); Raise(nameof(Y2));
        }
        Raise(nameof(X)); Raise(nameof(Y)); Raise(nameof(Width)); Raise(nameof(Height)); Raise(nameof(Length));
    }

    public ShapeClip CloneWithNewId()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<ShapeClip>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
        c.Id = Guid.NewGuid().ToString("N");
        return c;
    }
}

/// <summary>Look of the last created / edited shape – the starting point for the next one (saved with the project).</summary>
public sealed class ShapeStyle
{
    public string StrokeColor { get; set; } = "#FFFF3B4E";
    public double StrokeThickness { get; set; } = 6;
    public bool IsFilled { get; set; }
    public string FillColor { get; set; } = "#40FF3B4E";
    public ShapeLineStyle LineStyle { get; set; } = ShapeLineStyle.Solid;
    public double CornerRadius { get; set; } = 8;
    public bool Shadow { get; set; } = true;
    public double FadeIn { get; set; } = 0.2;
    public double FadeOut { get; set; } = 0.2;
    public double Duration { get; set; } = 3;

    public static readonly HashSet<string> StyleProperties =
    [
        nameof(ShapeClip.StrokeColor), nameof(ShapeClip.StrokeThickness), nameof(ShapeClip.IsFilled), nameof(ShapeClip.FillColor),
        nameof(ShapeClip.LineStyle), nameof(ShapeClip.CornerRadius), nameof(ShapeClip.Shadow),
        nameof(ShapeClip.FadeIn), nameof(ShapeClip.FadeOut), nameof(ShapeClip.Duration),
    ];

    public static ShapeStyle From(ShapeClip s) => new()
    {
        StrokeColor = s.StrokeColor, StrokeThickness = s.StrokeThickness, IsFilled = s.IsFilled, FillColor = s.FillColor,
        LineStyle = s.LineStyle, CornerRadius = s.CornerRadius, Shadow = s.Shadow,
        FadeIn = s.FadeIn, FadeOut = s.FadeOut, Duration = s.Duration,
    };

    /// <summary>
    /// Applies the look. Spotlights keep their own fill (the dim colour) – a translucent red highlighter
    /// colour would make a poor spotlight, and vice versa.
    /// </summary>
    public void ApplyTo(ShapeClip s)
    {
        s.StrokeColor = StrokeColor;
        s.StrokeThickness = StrokeThickness;
        s.LineStyle = LineStyle;
        s.CornerRadius = CornerRadius;
        s.Shadow = Shadow;
        s.FadeIn = FadeIn;
        s.FadeOut = FadeOut;
        if (!s.IsSpotlight)
        {
            s.IsFilled = IsFilled;
            s.FillColor = FillColor;
        }
    }

    public bool SameAs(ShapeStyle? o) => o != null &&
        StrokeColor == o.StrokeColor && StrokeThickness == o.StrokeThickness && IsFilled == o.IsFilled && FillColor == o.FillColor &&
        LineStyle == o.LineStyle && CornerRadius == o.CornerRadius && Shadow == o.Shadow &&
        FadeIn == o.FadeIn && FadeOut == o.FadeOut && Duration == o.Duration;
}
