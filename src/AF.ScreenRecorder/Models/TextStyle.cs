namespace AF.ScreenRecorder.Models;

/// <summary>
/// The settings of the most recently created / edited text box. New text boxes start with them,
/// and they are saved with the project (<see cref="Project.LastTextStyle"/>).
/// Everything except the text itself and the start time.
/// </summary>
public sealed class TextStyle
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Duration { get; set; } = 4;
    public string Background { get; set; } = "#D91E2230";
    public string Foreground { get; set; } = "#FFFFFFFF";
    public TextHAlign HAlign { get; set; } = TextHAlign.Center;
    public TextVAlign VAlign { get; set; } = TextVAlign.Center;
    public double Padding { get; set; }
    public double CornerRadius { get; set; }
    public double FadeIn { get; set; } = 0.25;
    public double FadeOut { get; set; } = 0.25;
    public string FontFamily { get; set; } = "Segoe UI";
    public bool Bold { get; set; }

    /// <summary>Text-clip properties that belong to the style (Start and Text do not).</summary>
    public static readonly HashSet<string> StyleProperties =
    [
        nameof(TextClip.X), nameof(TextClip.Y), nameof(TextClip.Width), nameof(TextClip.Height), nameof(TextClip.Duration),
        nameof(TextClip.Background), nameof(TextClip.Foreground), nameof(TextClip.HAlign), nameof(TextClip.VAlign),
        nameof(TextClip.Padding), nameof(TextClip.CornerRadius), nameof(TextClip.FadeIn), nameof(TextClip.FadeOut),
        nameof(TextClip.FontFamily), nameof(TextClip.Bold),
    ];

    public static TextStyle From(TextClip c) => new()
    {
        X = c.X, Y = c.Y, Width = c.Width, Height = c.Height, Duration = c.Duration,
        Background = c.Background, Foreground = c.Foreground, HAlign = c.HAlign, VAlign = c.VAlign,
        Padding = c.Padding, CornerRadius = c.CornerRadius, FadeIn = c.FadeIn, FadeOut = c.FadeOut,
        FontFamily = c.FontFamily, Bold = c.Bold,
    };

    /// <summary>Applies the style; the box is kept inside the video (in case the output size changed).</summary>
    public void ApplyTo(TextClip c, double videoWidth, double videoHeight)
    {
        double w = Math.Min(Width, videoWidth), h = Math.Min(Height, videoHeight);
        c.Width = w;
        c.Height = h;
        c.X = Math.Clamp(X, 0, Math.Max(0, videoWidth - w));
        c.Y = Math.Clamp(Y, 0, Math.Max(0, videoHeight - h));
        c.Background = Background;
        c.Foreground = Foreground;
        c.HAlign = HAlign;
        c.VAlign = VAlign;
        c.Padding = Padding;
        c.CornerRadius = CornerRadius;
        c.FadeIn = FadeIn;
        c.FadeOut = FadeOut;
        c.FontFamily = FontFamily;
        c.Bold = Bold;
    }

    public bool SameAs(TextStyle? o) => o != null &&
        X == o.X && Y == o.Y && Width == o.Width && Height == o.Height && Duration == o.Duration &&
        Background == o.Background && Foreground == o.Foreground && HAlign == o.HAlign && VAlign == o.VAlign &&
        Padding == o.Padding && CornerRadius == o.CornerRadius && FadeIn == o.FadeIn && FadeOut == o.FadeOut &&
        FontFamily == o.FontFamily && Bold == o.Bold;
}
