using System.Text.Json.Serialization;

namespace AF.ScreenRecorder.Models;

/// <summary>Outline of the camera overlay.</summary>
public enum CameraShape { Rectangle, Rounded, Circle }

/// <summary>
/// A part of the camera recording on the camera track, shown as a picture-in-picture overlay on top of the screen video.
/// Like a voice clip it is linked to a video clip and always plays in sync with its picture: <see cref="In"/> / <see cref="Out"/>
/// are times of the SCREEN recording, so cutting, splitting, reordering or deleting the video does the same to the camera.
/// Position and size are stored per clip – split the camera clip to move or resize the overlay at a certain moment,
/// hide a part with <see cref="Hidden"/> (or delete it), or mute the whole track (<see cref="Project.CameraMuted"/>).
/// </summary>
public sealed class CameraClip : ObservableObject
{
    private string _videoClipId = "";
    private double _in, _out;
    private bool _hidden;
    private double _x = 40, _y = 40, _width = 320;
    private CameraShape _shape = CameraShape.Rounded;
    private double _zoom = 1;
    private bool _mirror;
    private double _borderWidth = 4;
    private string _borderColor = "#FFFFFFFF";
    private double _fadeIn = 0.3, _fadeOut = 0.3;
    private double _cameraAspect = 16.0 / 9;
    private string _sourceName = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>The video clip this camera part belongs to.</summary>
    public string VideoClipId { get => _videoClipId; set => Set(ref _videoClipId, value ?? ""); }
    /// <summary>The screen recording whose camera file is shown (see <see cref="MediaSource.CameraPath"/>).</summary>
    public string SourceId { get; set; } = "";

    /// <summary>Range in the time of the screen recording (seconds).</summary>
    public double In { get => _in; set => Set(ref _in, Math.Round(Math.Max(0, value), 3)); }
    public double Out { get => _out; set => Set(ref _out, Math.Round(Math.Max(0, value), 3)); }

    /// <summary>Not shown in the video (the clip stays on the track, e.g. to show it again later).</summary>
    public bool Hidden { get => _hidden; set => Set(ref _hidden, value); }

    // ---- placement in output video pixels; the height follows from the width and the aspect ratio ----
    public double X { get => _x; set { if (Set(ref _x, Math.Round(value))) Raise(nameof(Bounds)); } }
    public double Y { get => _y; set { if (Set(ref _y, Math.Round(value))) Raise(nameof(Bounds)); } }
    public double Width
    {
        get => _width;
        set { if (Set(ref _width, Math.Round(Math.Clamp(value, 32, 8000)))) { Raise(nameof(Height)); Raise(nameof(Bounds)); } }
    }
    [JsonIgnore] public double Height => Math.Round(Width / FrameAspect);

    public CameraShape Shape
    {
        get => _shape;
        set { if (Set(ref _shape, value)) { Raise(nameof(Height)); Raise(nameof(Bounds)); Raise(nameof(IsCircle)); } }
    }
    [JsonIgnore] public bool IsCircle => Shape == CameraShape.Circle;

    /// <summary>1 … 3: enlarges the centre of the camera picture (crops the room around the person).</summary>
    public double Zoom { get => _zoom; set => Set(ref _zoom, Math.Round(Math.Clamp(value, 1, 3), 2)); }
    /// <summary>Flips the picture horizontally (as people are used to seeing themselves).</summary>
    public bool Mirror { get => _mirror; set => Set(ref _mirror, value); }
    /// <summary>Frame around the overlay in output pixels (0 = none).</summary>
    public double BorderWidth { get => _borderWidth; set => Set(ref _borderWidth, Math.Round(Math.Clamp(value, 0, 40), 1)); }
    /// <summary>#AARRGGBB</summary>
    public string BorderColor { get => _borderColor; set => Set(ref _borderColor, value); }
    public double FadeIn { get => _fadeIn; set => Set(ref _fadeIn, Math.Clamp(value, 0, 5)); }
    public double FadeOut { get => _fadeOut; set => Set(ref _fadeOut, Math.Clamp(value, 0, 5)); }

    /// <summary>Width / height of the camera picture (runtime, from the source).</summary>
    [JsonIgnore]
    public double CameraAspect
    {
        get => _cameraAspect;
        set { if (Set(ref _cameraAspect, value > 0.1 ? value : 16.0 / 9)) { Raise(nameof(Height)); Raise(nameof(Bounds)); } }
    }

    /// <summary>Aspect ratio of the overlay: the camera's own, square for the circle.</summary>
    [JsonIgnore] public double FrameAspect => Shape == CameraShape.Circle ? 1 : CameraAspect;

    /// <summary>Overlay rectangle in output pixels.</summary>
    [JsonIgnore] public System.Windows.Rect Bounds => new(X, Y, Width, Height);

    [JsonIgnore] public string SourceName { get => _sourceName; set => Set(ref _sourceName, value); }

    private CameraBackground _background = CameraBackground.Original;
    private string _backgroundColor = "#FF1E2A44";
    private double _backgroundBlur = 6;
    /// <summary>Background behind the person (needs the AI mask of the recording, see <see cref="MediaSource.CameraMaskPath"/>).</summary>
    public CameraBackground Background { get => _background; set { if (Set(ref _background, value)) Raise(nameof(UsesMask)); } }
    public string BackgroundColor { get => _backgroundColor; set => Set(ref _backgroundColor, value); }
    /// <summary>1 … 10: strength of the background blur.</summary>
    public double BackgroundBlur { get => _backgroundBlur; set => Set(ref _backgroundBlur, Math.Round(Math.Clamp(value, 1, 10), 1)); }
    [JsonIgnore] public bool UsesMask => Background != CameraBackground.Original;

    /// <summary>The screen recording (runtime, for the lip-sync setting in the properties). Deliberately not notifying.</summary>
    [JsonIgnore] public MediaSource? Source { get; set; }

    /// <summary>Sets position and size from a rectangle (the height is derived from the width).</summary>
    public void SetBounds(double x, double y, double width)
    {
        Width = width;
        X = x;
        Y = y;
    }

    public CameraStyle GetStyle() => new(X, Y, Width, Shape, Zoom, Mirror, BorderWidth, BorderColor, FadeIn, FadeOut)
    {
        Background = Background, BackgroundColor = BackgroundColor, BackgroundBlur = BackgroundBlur,
    };

    public void ApplyStyle(CameraStyle s)
    {
        Shape = s.Shape;
        Width = s.Width;
        X = s.X;
        Y = s.Y;
        Zoom = s.Zoom;
        Mirror = s.Mirror;
        BorderWidth = s.BorderWidth;
        BorderColor = s.BorderColor;
        FadeIn = s.FadeIn;
        FadeOut = s.FadeOut;
        Background = s.Background;
        BackgroundColor = s.BackgroundColor;
        BackgroundBlur = s.BackgroundBlur;
    }

    public CameraClip CloneWithNewId()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<CameraClip>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
        c.Id = Guid.NewGuid().ToString("N");
        c.CameraAspect = CameraAspect;
        c.SourceName = SourceName;
        c.Source = Source;
        return c;
    }
}

/// <summary>Look and placement of a camera overlay – remembered for the next recording (saved with the project).</summary>
public sealed record CameraStyle(double X, double Y, double Width, CameraShape Shape, double Zoom, bool Mirror,
    double BorderWidth, string BorderColor, double FadeIn, double FadeOut)
{
    public CameraBackground Background { get; init; }
    public string BackgroundColor { get; init; } = "#FF1E2A44";
    public double BackgroundBlur { get; init; } = 6;
}

/// <summary>
/// The visible part of a camera clip on the output timeline. SrcIn/SrcOut are times of the screen recording;
/// <see cref="CamIn"/> is the matching position in the camera file.
/// </summary>
public sealed record CameraSegment(CameraClip Camera, VideoClipLayout Clip, double Start, double End, double SrcIn, double SrcOut, double CamIn)
{
    public double Duration => End - Start;
}

public static class CameraMath
{
    public static CameraShape[] Shapes { get; } = Enum.GetValues<CameraShape>();
    public static CameraBackground[] Backgrounds { get; } = Enum.GetValues<CameraBackground>();

    /// <summary>
    /// Where each camera clip is visible: the overlap of its range with its video clip and with the time span in which
    /// the camera really recorded (it usually starts a fraction of a second after the screen).
    /// </summary>
    public static List<CameraSegment> Layout(Project p, IList<VideoClipLayout> layout)
    {
        var byId = new Dictionary<string, VideoClipLayout>();
        foreach (var l in layout) byId[l.Clip.Id] = l;
        var result = new List<CameraSegment>();
        foreach (var c in p.CameraClips)
        {
            if (!byId.TryGetValue(c.VideoClipId, out var l)) continue;
            var src = p.FindSource(c.SourceId);
            if (src is not { HasCamera: true }) continue;
            double off = src.CameraEffectiveOffset;
            double a = Math.Max(Math.Max(c.In, l.Clip.In), off);
            double b = Math.Min(Math.Min(c.Out, l.Clip.Out), off + src.CameraDuration);
            if (b - a < 0.02) continue;
            double start = l.Start + (a - l.Clip.In);
            result.Add(new CameraSegment(c, l, start, start + (b - a), a, b, a - off));
        }
        return result;
    }

    /// <summary>A shown camera segment with the fades that really apply.</summary>
    public sealed record VisibleCamera(CameraSegment Segment, double FadeIn, double FadeOut)
    {
        public CameraClip Camera => Segment.Camera;
        public double Start => Segment.Start;
        public double End => Segment.End;

        /// <summary>Opacity at time t (fade in / out).</summary>
        public double AlphaAt(double t)
        {
            double local = t - Start, dur = End - Start, a = 1;
            if (FadeIn > 0.01 && local < FadeIn) a = local / FadeIn;
            if (FadeOut > 0.01 && dur - local < FadeOut) a = Math.Min(a, (dur - local) / FadeOut);
            return Math.Clamp(a, 0, 1);
        }
    }

    /// <summary>
    /// The camera segments that are really shown (track not muted, clip not hidden), in timeline order. A fade is only used
    /// where the overlay appears or disappears – not at a cut where the next camera part continues seamlessly.
    /// </summary>
    public static List<VisibleCamera> Visible(Project p, IList<VideoClipLayout> layout)
    {
        var result = new List<VisibleCamera>();
        if (p.CameraMuted) return result;
        var segs = Layout(p, layout).Where(s => !s.Camera.Hidden).OrderBy(s => s.Start).ToList();
        foreach (var s in segs)
        {
            bool continues = segs.Any(o => o != s && o.Start < s.Start - 0.001 && o.End >= s.Start - 0.05);
            bool goesOn = segs.Any(o => o != s && o.End > s.End + 0.001 && o.Start <= s.End + 0.05);
            double fi = continues ? 0 : Math.Min(s.Camera.FadeIn, s.Duration / 2);
            double fo = goesOn ? 0 : Math.Min(s.Camera.FadeOut, s.Duration / 2);
            result.Add(new VisibleCamera(s, fi, fo));
        }
        return result;
    }

    /// <summary>Default placement: bottom right, a quarter of the video width, with a small margin.</summary>
    public static CameraStyle DefaultStyle(int outputWidth, int outputHeight, double cameraAspect)
    {
        double W = Math.Max(64, outputWidth), H = Math.Max(64, outputHeight);
        double w = Math.Round(W * 0.24), margin = Math.Round(W * 0.025);
        double h = w / (cameraAspect > 0.1 ? cameraAspect : 16.0 / 9);
        return new CameraStyle(W - w - margin, H - h - margin, w, CameraShape.Rounded, 1, false, 4, "#FFFFFFFF", 0.3, 0.3);
    }

    /// <summary>Creates the camera clip for a new video clip of a recording with camera.</summary>
    public static CameraClip? CreateFor(VideoClip clip, MediaSource source, CameraStyle style)
    {
        if (!source.HasCamera) return null;
        var c = new CameraClip
        {
            VideoClipId = clip.Id, SourceId = source.Id, In = clip.In, Out = clip.Out,
            CameraAspect = source.CameraAspect, SourceName = source.DisplayName,
        };
        c.ApplyStyle(style);
        return c;
    }
}
