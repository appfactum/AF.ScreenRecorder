using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AF.ScreenRecorder.Models;

public enum MediaKind { Video, Audio }

public enum TextHAlign { Left, Center, Right }

public enum TextVAlign { Top, Center, Bottom }

/// <summary>A media file referenced by the project (a recording, an imported video or an MP3).</summary>
public sealed class MediaSource : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public MediaKind Kind { get; set; }
    public string Path { get; set; } = "";
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Audio streams of a video file (recorded system audio / microphone, or the original sound).</summary>
    public List<AudioStreamInfo> AudioStreams { get; set; } = new();
    /// <summary>Mouse clicks recorded with this video (source time + source pixels).</summary>
    public List<ClickEvent> Clicks { get; set; } = new();

    // ---- camera recorded together with the screen (a separate file, see the camera track) ----
    /// <summary>File of the camera recording made together with this screen recording (null = none).</summary>
    public string? CameraPath { get; set; }
    /// <summary>Name of the camera that was used.</summary>
    public string? CameraDevice { get; set; }
    /// <summary>Measured start of the camera file in screen time: camera time = screen time − offset.</summary>
    public double CameraOffset { get; set; }
    public double CameraDuration { get; set; }
    public int CameraWidth { get; set; }
    public int CameraHeight { get; set; }

    private double _cameraSync;
    /// <summary>Manual fine-tuning of the lip sync between screen and camera (seconds, + = camera later).</summary>
    public double CameraSync { get => _cameraSync; set => Set(ref _cameraSync, Math.Round(Math.Clamp(value, -2, 2), 3)); }

    /// <summary>AI background mask of the camera (grayscale video, white = person), made on request.</summary>
    public string? CameraMaskPath { get; set; }
    [JsonIgnore] public bool HasCameraMask => !string.IsNullOrEmpty(CameraMaskPath) && System.IO.File.Exists(CameraMaskPath);

    /// <summary>Keyboard shortcuts pressed during the recording (source time).</summary>
    public List<KeyEvent> Keys { get; set; } = new();
    /// <summary>Chapter markers set during the recording (source time).</summary>
    public List<double> RecordedMarkers { get; set; } = new();
    /// <summary>Cursor recorded separately ("*.cursor.json"); the video itself has no cursor then.</summary>
    public string? CursorPath { get; set; }
    [JsonIgnore] public bool HasSeparateCursor => !string.IsNullOrEmpty(CursorPath);

    [JsonIgnore] public bool HasCamera => !string.IsNullOrEmpty(CameraPath) && CameraDuration > 0;
    [JsonIgnore] public double CameraEffectiveOffset => CameraOffset + CameraSync;
    [JsonIgnore] public double CameraAspect => CameraWidth > 0 && CameraHeight > 0 ? (double)CameraWidth / CameraHeight : 16.0 / 9;

    [JsonIgnore] public string DisplayName => System.IO.Path.GetFileName(Path);
}

/// <summary>A cut section of a video source placed on the (sequential) video track.</summary>
public sealed class VideoClip : ObservableObject
{
    private double _in, _out;
    private TransitionKind _transition = TransitionKind.None;
    private double _transitionDuration = 0.8;
    private bool _isFirst, _hasSound, _hasMic;
    private double _volume = 1, _micVolume = 1;
    private double _sourceDuration;
    private string _sourceName = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceId { get; set; } = "";

    private bool _isBlack;
    /// <summary>
    /// A generated clip that only shows a black picture (e.g. a gap dragged open on the video track).
    /// It has no source file and no sound; In/Out simply span its duration.
    /// </summary>
    public bool IsBlack
    {
        get => _isBlack;
        set { if (Set(ref _isBlack, value)) Raise(nameof(DisplayTitle)); }
    }

    /// <summary>Longest possible black clip (also the limit when dragging its right edge).</summary>
    public const double MaxBlackDuration = 3600;

    /// <summary>Start of the section inside the source (seconds).</summary>
    public double In
    {
        get => _in;
        set { if (Set(ref _in, Math.Round(value, 3))) { Raise(nameof(Duration)); Raise(nameof(EditableDuration)); } }
    }

    /// <summary>End of the section inside the source (seconds).</summary>
    public double Out
    {
        get => _out;
        set { if (Set(ref _out, Math.Round(value, 3))) { Raise(nameof(Duration)); Raise(nameof(EditableDuration)); } }
    }

    /// <summary>Duration as an editable value (used for black clips in the properties panel).</summary>
    [JsonIgnore]
    public double EditableDuration
    {
        get => Duration;
        set => Out = In + Math.Clamp(value, 0.2, MaxBlackDuration);
    }

    [JsonIgnore] public string DisplayTitle => IsBlack ? (IsPlainBlack ? L.T("Black Clip") : L.T("Color Clip")) : L.T("Video Clip");

    private string _color = "#FF000000";
    /// <summary>Colour of a generated clip (<see cref="IsBlack"/>): black or e.g. the brand colour of an intro.</summary>
    public string Color { get => _color; set { if (Set(ref _color, value ?? "#FF000000")) { Raise(nameof(DisplayTitle)); Raise(nameof(IsPlainBlack)); } } }
    [JsonIgnore] public bool IsPlainBlack => string.Equals(Color, "#FF000000", StringComparison.OrdinalIgnoreCase);

    public static VideoClip CreateBlack(double duration) => new()
    {
        IsBlack = true, SourceId = "", In = 0, Out = Math.Round(Math.Clamp(duration, 0.2, MaxBlackDuration), 3),
    };

    /// <summary>Transition that leads INTO this clip from the previous one.</summary>
    public TransitionKind Transition { get => _transition; set => Set(ref _transition, value); }

    public double TransitionDuration { get => _transitionDuration; set => Set(ref _transitionDuration, Math.Round(value, 2)); }

    [JsonIgnore] public double Duration => Math.Max(0, Out - In);

    /// <summary>Volume of the clip's own sound (system audio / original audio), 0 … 2.</summary>
    public double Volume { get => _volume; set => Set(ref _volume, Math.Clamp(value, 0, 2)); }
    /// <summary>Volume of the recorded microphone, 0 … 2.</summary>
    public double MicVolume { get => _micVolume; set => Set(ref _micVolume, Math.Clamp(value, 0, 2)); }

    // ---- runtime helpers (not persisted) ----
    [JsonIgnore] public bool IsFirst { get => _isFirst; set => Set(ref _isFirst, value); }
    [JsonIgnore] public double SourceDuration { get => _sourceDuration; set => Set(ref _sourceDuration, value); }
    [JsonIgnore] public string SourceName { get => _sourceName; set => Set(ref _sourceName, value); }
    [JsonIgnore] public bool HasSound { get => _hasSound; set { if (Set(ref _hasSound, value)) Raise(nameof(HasAudio)); } }
    [JsonIgnore] public bool HasMic { get => _hasMic; set { if (Set(ref _hasMic, value)) Raise(nameof(HasAudio)); } }
    [JsonIgnore] public bool HasAudio => HasSound || HasMic;

    public VideoClip CloneWithNewId()
    {
        // JSON round trip instead of MemberwiseClone: must not copy event subscribers
        var c = System.Text.Json.JsonSerializer.Deserialize<VideoClip>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
        c.SourceDuration = SourceDuration;
        c.SourceName = SourceName;
        c.Id = Guid.NewGuid().ToString("N");
        return c;
    }
}

/// <summary>A text overlay box; behaves like a clip on the text track.</summary>
public sealed class TextClip : ObservableObject
{
    private double _start, _duration = 3;
    private double _x = 80, _y = 80, _width = 640, _height = 140;
    private string _text = L.T("Your text here");
    private string _background = "#D91E2230";
    private string _foreground = "#FFFFFFFF";
    private TextHAlign _hAlign = TextHAlign.Center;
    private TextVAlign _vAlign = TextVAlign.Center;
    private double _padding = 18, _cornerRadius = 10, _fadeIn = 0.25, _fadeOut = 0.25;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public double Start { get => _start; set { if (Set(ref _start, Math.Round(Math.Max(0, value), 3))) Raise(nameof(End)); } }
    public double Duration { get => _duration; set { if (Set(ref _duration, Math.Round(Math.Max(0.1, value), 3))) Raise(nameof(End)); } }
    [JsonIgnore] public double End => Start + Duration;

    /// <summary>Box geometry in output video pixels.</summary>
    public double X { get => _x; set => Set(ref _x, Math.Round(value)); }
    public double Y { get => _y; set => Set(ref _y, Math.Round(value)); }
    public double Width { get => _width; set => Set(ref _width, Math.Round(Math.Max(16, value))); }
    public double Height { get => _height; set => Set(ref _height, Math.Round(Math.Max(16, value))); }

    public string Text { get => _text; set => Set(ref _text, value ?? ""); }
    /// <summary>#AARRGGBB</summary>
    public string Background { get => _background; set => Set(ref _background, value); }
    /// <summary>#AARRGGBB</summary>
    public string Foreground { get => _foreground; set => Set(ref _foreground, value); }
    public TextHAlign HAlign { get => _hAlign; set => Set(ref _hAlign, value); }
    public TextVAlign VAlign { get => _vAlign; set => Set(ref _vAlign, value); }
    public double Padding { get => _padding; set => Set(ref _padding, Math.Max(0, value)); }
    public double CornerRadius { get => _cornerRadius; set => Set(ref _cornerRadius, Math.Max(0, value)); }
    public double FadeIn { get => _fadeIn; set => Set(ref _fadeIn, Math.Max(0, value)); }
    public double FadeOut { get => _fadeOut; set => Set(ref _fadeOut, Math.Max(0, value)); }

    private string _fontFamily = "Segoe UI";
    private bool _bold;
    /// <summary>Font of the text (e.g. the brand font).</summary>
    public string FontFamily { get => _fontFamily; set => Set(ref _fontFamily, string.IsNullOrWhiteSpace(value) ? "Segoe UI" : value); }
    /// <summary>Bold (otherwise semibold is used for the classic look).</summary>
    public bool Bold { get => _bold; set => Set(ref _bold, value); }

    public TextClip CloneWithNewId()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<TextClip>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
        c.Id = Guid.NewGuid().ToString("N");
        return c;
    }
}

/// <summary>A section of an MP3 placed on the music track.</summary>
public sealed class AudioClip : ObservableObject
{
    private double _start, _in, _duration, _volume = 0.8, _fadeIn = 1, _fadeOut = 2;
    private double _sourceDuration;
    private string _sourceName = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceId { get; set; } = "";

    public double Start { get => _start; set { if (Set(ref _start, Math.Round(Math.Max(0, value), 3))) Raise(nameof(End)); } }
    /// <summary>Offset inside the audio file.</summary>
    public double In { get => _in; set => Set(ref _in, Math.Round(Math.Max(0, value), 3)); }
    public double Duration { get => _duration; set { if (Set(ref _duration, Math.Round(Math.Max(0.1, value), 3))) Raise(nameof(End)); } }
    [JsonIgnore] public double End => Start + Duration;

    /// <summary>0 … 2 (100 % = 1).</summary>
    public double Volume { get => _volume; set => Set(ref _volume, Math.Clamp(value, 0, 2)); }
    public double FadeIn { get => _fadeIn; set => Set(ref _fadeIn, Math.Max(0, value)); }
    public double FadeOut { get => _fadeOut; set => Set(ref _fadeOut, Math.Max(0, value)); }

    [JsonIgnore] public double SourceDuration { get => _sourceDuration; set => Set(ref _sourceDuration, value); }
    [JsonIgnore] public string SourceName { get => _sourceName; set => Set(ref _sourceName, value); }
}

public sealed class Project : ObservableObject
{
    private int _outputWidth, _outputHeight;
    private int _fps = 30;
    private TextStyle? _lastTextStyle;

    /// <summary>Settings of the last created / edited text box – the starting point for the next one (saved with the project).</summary>
    public TextStyle? LastTextStyle { get => _lastTextStyle; set => Set(ref _lastTextStyle, value); }

    private CameraStyle? _lastCameraStyle;
    /// <summary>Placement and look of the last edited camera overlay – used for the next recording (saved with the project).</summary>
    public CameraStyle? LastCameraStyle { get => _lastCameraStyle; set => Set(ref _lastCameraStyle, value); }

    private bool _cameraMuted;
    /// <summary>Mute of the camera track: no camera overlay at all in preview and export (the clips stay).</summary>
    public bool CameraMuted { get => _cameraMuted; set => Set(ref _cameraMuted, value); }

    // ---- tutorial features ----
    private bool _showKeys = true;
    private KeyOverlayPosition _keyPosition = KeyOverlayPosition.BottomCenter;
    private double _keySize = 1, _keyDuration = 1.4;
    /// <summary>Show the recorded keyboard shortcuts in the video.</summary>
    public bool ShowKeys { get => _showKeys; set => Set(ref _showKeys, value); }
    public KeyOverlayPosition KeyPosition { get => _keyPosition; set => Set(ref _keyPosition, value); }
    public double KeySize { get => _keySize; set => Set(ref _keySize, Math.Round(Math.Clamp(value, 0.5, 2.5), 2)); }
    public double KeyDuration { get => _keyDuration; set => Set(ref _keyDuration, Math.Round(Math.Clamp(value, 0.5, 5), 2)); }

    private double _cursorScale = 1.5, _cursorSmoothing = 0.5, _cursorIdle = 3;
    private bool _hideIdleCursor = true;
    /// <summary>Size of a separately recorded cursor in the video (1 = original).</summary>
    public double CursorScale { get => _cursorScale; set => Set(ref _cursorScale, Math.Round(Math.Clamp(value, 0.5, 4), 2)); }
    /// <summary>0 … 1: how strongly shaky mouse movements are smoothed.</summary>
    public double CursorSmoothing { get => _cursorSmoothing; set { if (Set(ref _cursorSmoothing, Math.Round(Math.Clamp(value, 0, 1), 2))) Raise(nameof(CursorSmoothingPercent)); } }
    [JsonIgnore] public double CursorSmoothingPercent { get => Math.Round(CursorSmoothing * 100); set => CursorSmoothing = value / 100; }
    /// <summary>Hide the cursor when it does not move for <see cref="CursorIdleSeconds"/>.</summary>
    public bool HideIdleCursor { get => _hideIdleCursor; set => Set(ref _hideIdleCursor, value); }
    public double CursorIdleSeconds { get => _cursorIdle; set => Set(ref _cursorIdle, Math.Round(Math.Clamp(value, 0.5, 30), 1)); }

    /// <summary>Zooms on the zoom track (applied to the screen video).</summary>
    public ObservableCollection<ZoomClip> ZoomClips { get; set; } = new();
    /// <summary>Chapter markers (timeline time).</summary>
    public ObservableCollection<ChapterMarker> Markers { get; set; } = new();
    private double _autoZoomScale = 1.8;
    public double AutoZoomScale { get => _autoZoomScale; set => Set(ref _autoZoomScale, Math.Round(Math.Clamp(value, 1.1, 4), 2)); }

    private ShapeStyle? _lastShapeStyle;
    /// <summary>Look of the last created / edited shape – the starting point for the next one (saved with the project).</summary>
    public ShapeStyle? LastShapeStyle { get => _lastShapeStyle; set => Set(ref _lastShapeStyle, value); }
    private bool _showClicks = true;
    private string _leftClickColor = "#FF4F8CFF", _doubleClickColor = "#FFFFB020", _rightClickColor = "#FFFF4DB8";
    private double _clickEffectSize = 1.0;

    public int Version { get; set; } = 1;
    public ObservableCollection<MediaSource> Sources { get; set; } = new();
    public ObservableCollection<VideoClip> VideoClips { get; set; } = new();
    public ObservableCollection<TextClip> TextClips { get; set; } = new();
    /// <summary>Geometric figures (shape track): rectangles, ellipses, lines, arrows, spotlights.</summary>
    public ObservableCollection<ShapeClip> ShapeClips { get; set; } = new();
    /// <summary>Microphone recordings on the separate voice track, each linked to a video clip.</summary>
    public ObservableCollection<VoiceClip> VoiceClips { get; set; } = new();
    /// <summary>Camera recording parts on the camera track (picture-in-picture overlay), each linked to a video clip.</summary>
    public ObservableCollection<CameraClip> CameraClips { get; set; } = new();
    /// <summary>Volume automation of the whole music track (empty = no automation).</summary>
    public ObservableCollection<VolumePoint> MusicAutomation { get; set; } = new();
    public ObservableCollection<AudioClip> AudioClips { get; set; } = new();

    public int OutputWidth { get => _outputWidth; set => Set(ref _outputWidth, value); }
    public int OutputHeight { get => _outputHeight; set => Set(ref _outputHeight, value); }
    public int Fps { get => _fps; set => Set(ref _fps, Math.Clamp(value, 5, 120)); }

    // ---- mouse click effects (applied to all recorded clicks) ----
    public bool ShowClicks { get => _showClicks; set => Set(ref _showClicks, value); }
    public string LeftClickColor { get => _leftClickColor; set => Set(ref _leftClickColor, value); }
    public string DoubleClickColor { get => _doubleClickColor; set => Set(ref _doubleClickColor, value); }
    public string RightClickColor { get => _rightClickColor; set => Set(ref _rightClickColor, value); }
    /// <summary>Scale of the click effect, 0.5 … 2.</summary>
    public double ClickEffectSize { get => _clickEffectSize; set => Set(ref _clickEffectSize, Math.Clamp(value, 0.5, 2)); }

    public string ClickColor(ClickKind kind) => kind switch
    {
        ClickKind.Double => DoubleClickColor,
        ClickKind.Right => RightClickColor,
        _ => LeftClickColor,
    };

    [JsonIgnore] public bool IsEmpty => VideoClips.Count == 0 && TextClips.Count == 0 && ShapeClips.Count == 0 && VoiceClips.Count == 0 && CameraClips.Count == 0 && AudioClips.Count == 0 && ZoomClips.Count == 0;

    public MediaSource? FindSource(string id) => Sources.FirstOrDefault(s => s.Id == id);

    /// <summary>Fills the runtime-only helper properties of the clips.</summary>
    public void ResolveReferences()
    {
        for (int i = 0; i < VideoClips.Count; i++)
        {
            var c = VideoClips[i];
            c.IsFirst = i == 0;
            if (c.IsBlack)
            {
                c.SourceDuration = VideoClip.MaxBlackDuration;
                c.SourceName = c.IsPlainBlack ? "Black" : "Color";
                c.HasSound = c.HasMic = false;
                continue;
            }
            var s = FindSource(c.SourceId);
            c.SourceDuration = s?.Duration ?? c.Out;
            c.SourceName = s?.DisplayName ?? "(missing)";
            c.HasSound = s?.AudioStreams.Any(x => !x.IsMicrophone && !x.SeparateTrack) == true;
            c.HasMic = s?.AudioStreams.Any(x => x.IsMicrophone && !x.SeparateTrack) == true;
        }
        foreach (var v in VoiceClips) v.SourceName = FindSource(v.SourceId)?.DisplayName ?? "(missing)";
        foreach (var c in CameraClips)
        {
            var s = FindSource(c.SourceId);
            c.SourceName = s?.CameraDevice ?? s?.DisplayName ?? "(missing)";
            c.Source = s;
            if (s != null) c.CameraAspect = s.CameraAspect;
        }
        foreach (var a in AudioClips)
        {
            var s = FindSource(a.SourceId);
            a.SourceDuration = s?.Duration ?? (a.In + a.Duration);
            a.SourceName = s?.DisplayName ?? "(missing)";
        }
        // (pattern variables of an if condition belong to the whole method → a name not used by the loops above)
        if ((OutputWidth <= 0 || OutputHeight <= 0) && Sources.FirstOrDefault(x => x.Kind == MediaKind.Video) is { } firstVideo)
        {
            OutputWidth = firstVideo.Width & ~1;
            OutputHeight = firstVideo.Height & ~1;
        }
    }

    // ---------------- serialization ----------------

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static Project FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<Project>(json, JsonOptions) ?? new Project();
        p.ResolveReferences();
        return p;
    }
}
