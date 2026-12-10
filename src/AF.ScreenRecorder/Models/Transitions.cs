namespace AF.ScreenRecorder.Models;

public enum TransitionKind
{
    None,
    Fade,
    FadeBlack,
    FadeWhite,
    Dissolve,
    WipeLeft,
    WipeRight,
    WipeUp,
    WipeDown,
    SlideLeft,
    SlideRight,
    SlideUp,
    SlideDown,
    SmoothLeft,
    SmoothRight,
    CircleOpen,
    CircleClose,
    Radial,
    Pixelize,
    ZoomIn,
}

public sealed record TransitionInfo(TransitionKind Kind, string Name, string FfmpegName, string Description)
{
    // texts follow the user interface language (the catalog keeps the English originals)
    public string DisplayName => L.T(Name);
    public string DisplayDescription => L.T(Description);
}

public static class TransitionCatalog
{
    public static IReadOnlyList<TransitionInfo> All { get; } = new List<TransitionInfo>
    {
        new(TransitionKind.None,        "Cut (no transition)", "",            "Hard cut – the next clip starts immediately."),
        new(TransitionKind.Fade,        "Cross Fade",          "fade",        "Smoothly blends the two clips."),
        new(TransitionKind.FadeBlack,   "Fade Through Black",  "fadeblack",   "Fades to black, then into the next clip."),
        new(TransitionKind.FadeWhite,   "Fade Through White",  "fadewhite",   "Fades to white, then into the next clip."),
        new(TransitionKind.Dissolve,    "Dissolve",            "dissolve",    "Pixel-noise dissolve."),
        new(TransitionKind.WipeLeft,    "Wipe Left",           "wipeleft",    "A hard edge wipes from right to left."),
        new(TransitionKind.WipeRight,   "Wipe Right",          "wiperight",   "A hard edge wipes from left to right."),
        new(TransitionKind.WipeUp,      "Wipe Up",             "wipeup",      "A hard edge wipes upwards."),
        new(TransitionKind.WipeDown,    "Wipe Down",           "wipedown",    "A hard edge wipes downwards."),
        new(TransitionKind.SlideLeft,   "Slide Left",          "slideleft",   "The next clip pushes in from the right."),
        new(TransitionKind.SlideRight,  "Slide Right",         "slideright",  "The next clip pushes in from the left."),
        new(TransitionKind.SlideUp,     "Slide Up",            "slideup",     "The next clip pushes in from the bottom."),
        new(TransitionKind.SlideDown,   "Slide Down",          "slidedown",   "The next clip pushes in from the top."),
        new(TransitionKind.SmoothLeft,  "Smooth Left",         "smoothleft",  "Soft-edged wipe to the left."),
        new(TransitionKind.SmoothRight, "Smooth Right",        "smoothright", "Soft-edged wipe to the right."),
        new(TransitionKind.CircleOpen,  "Circle Open",         "circleopen",  "A growing circle reveals the next clip."),
        new(TransitionKind.CircleClose, "Circle Close",        "circleclose", "A shrinking circle reveals the next clip."),
        new(TransitionKind.Radial,      "Radial",              "radial",      "Clock-hand sweep."),
        new(TransitionKind.Pixelize,    "Pixelize",            "pixelize",    "Pixelates out and back in."),
        new(TransitionKind.ZoomIn,      "Zoom In",             "zoomin",      "Zooms into the outgoing clip."),
    };

    public static TransitionInfo Get(TransitionKind kind) => All.First(t => t.Kind == kind);
}
