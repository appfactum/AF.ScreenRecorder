using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using AF.ScreenRecorder.Controls;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;
using AF.ScreenRecorder.Services.Audio;
using AF.ScreenRecorder.Views;

namespace AF.ScreenRecorder;

/// <summary>Content of the properties panel when nothing is selected.</summary>
public sealed class ProjectSummary(Project project) : ObservableObject
{
    public string Resolution => project.OutputWidth > 0 ? $"{project.OutputWidth} × {project.OutputHeight} px" : L.T("– (defined by the first video)");
    public string Length => TimelineControl.FormatTime(TimelineMath.OutputDuration(project), true) + " min";
    public string Content =>
        L.F("{0} video clip(s), {1} text box(es), {2} shape(s), {3} voice part(s), {4} camera part(s), {5} music clip(s)", project.VideoClips.Count, project.TextClips.Count, project.ShapeClips.Count, project.VoiceClips.Count, project.CameraClips.Count, project.AudioClips.Count);
    public int[] FpsOptions { get; } = [15, 24, 25, 30, 50, 60];
    public int Fps { get => project.Fps; set { project.Fps = value; Raise(); } }

    /// <summary>Bound directly by the click-effect settings.</summary>
    public Project Project => project;

    public int ClickCount => project.Sources.Sum(s => s.Clicks.Count);
    public bool HasClicks => ClickCount > 0;
    public string ClickInfo => HasClicks
        ? L.F("{0} click(s) recorded. Each click shows an animated ring in the video.", ClickCount)
        : L.T("No clicks recorded yet. New recordings remember every click (see recording options).");

    // ---- keyboard shortcuts ----
    public KeyOverlayPosition[] KeyPositions { get; } = Enum.GetValues<KeyOverlayPosition>();
    public int KeyCount => project.Sources.Sum(s => s.Keys.Count);
    public string KeyInfo => KeyCount > 0
        ? L.F("{0} shortcut(s) recorded.", KeyCount)
        : L.T("No shortcuts recorded yet. Switch on “Record keyboard shortcuts” in the recording options.");

    // ---- cursor ----
    public bool HasSeparateCursor => project.Sources.Any(s => s.HasSeparateCursor);
    public string CursorInfo => HasSeparateCursor
        ? L.T("The cursor was recorded separately and is drawn by the editor – size, smoothing and hiding apply to it.")
        : L.T("The cursor is part of the video. Switch on “Record cursor separately” in the recording options to make it editable in new recordings.");

    // ---- chapters ----
    private (string Text, string? Warning) Chapters => ChapterMath.YouTube(project, TimelineMath.OutputDuration(project));
    public string ChapterText => project.Markers.Count == 0
        ? L.T("No chapters yet – press C at the playhead or double-click the ruler.")
        : Chapters.Text.TrimEnd();
    public string? ChapterWarning => project.Markers.Count == 0 ? null : Chapters.Warning;
    public bool HasChapterWarning => ChapterWarning != null;

    /// <summary>Updates the computed texts without rebuilding the panel (keeps open pickers / focus).</summary>
    public void Refresh() => Raise(string.Empty);
}

/// <summary>Installed font families for the font pickers.</summary>
public static class FontCatalog
{
    private static string[]? _names;
    public static string[] Names => _names ??= System.Windows.Media.Fonts.SystemFontFamilies
        .Select(f => f.Source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
}

public partial class MainWindow : Window, ITimelineHost, BrandWindow.IBrandActions
{
    private static string ProjectFilter => L.T("AF.DVR project (*.afdvr)|*.afdvr");
    private static string VideoFilter => L.T("Video files|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.webm;*.m4v;*.flv|All files|*.*");
    private static string AudioFilter => L.T("Audio files|*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.wma|MP3 files|*.mp3|All files|*.*");

    private Project _project = new();
    private readonly UndoManager _undo;
    private readonly FrameGrabber _grabber = new();
    private readonly Dictionary<string, Filmstrip> _filmstrips = new();
    private readonly Dictionary<string, Waveform> _waveforms = new();
    private readonly HashSet<string> _loadingMedia = new();
    private string? _projectPath;
    private bool _dirty;
    /// <summary>Recording area of this session (physical pixels), restored for the next recording step.</summary>
    private Int32Rect? _lastRecordingArea;
    private object? _selected;
    private bool _selecting, _inProjectChanged, _initializing = true, _syncingZoom;
    private bool _focusTextEditor;

    // preview / playback
    private bool _frameBusy, _framePending;
    private bool _playing, _playerOpened, _hidePlayerOnNextFrame;
    private TaskCompletionSource<bool>? _playerOpenTcs;
    // the player stays invisible until it has really advanced past the start position (no black flash)
    private bool _waitingForFirstFrame;
    private double _playStartPosition;
    private DateTime _playStartTime;

    // ---- live preview of the voice enhancement ----
    private VoiceEnhanceWindow? _voiceWindow;
    private readonly LiveVoicePlayer _liveVoice = new();
    /// <summary>The running playback plays the voice live (the preview video has no voice).</summary>
    private bool _liveActive;
    private double _liveStartAt;
    private DateTime _lastLiveCheck;
    private System.Windows.Threading.DispatcherTimer? _liveRestartTimer;
    // video clock for the live voice: last player position and when it was read (thread-safe)
    private readonly object _clockLock = new();
    private double _clockPos = double.NaN;
    private long _clockStamp;
    private string? _proxyPath, _proxyKey;
    private CancellationTokenSource? _busyCts;

    public MainWindow()
    {
        InitializeComponent();

        // own title bar: language switch + window buttons
        StateChanged += (_, _) => UpdateWindowChrome();
        SourceInitialized += (_, _) => UpdateWindowChrome();
        L.LanguageChanged += OnLanguageChanged;
        UpdateLanguageButton();

        _undo = new UndoManager(() => _project, RestoreProject);
        _undo.ProjectChanged += (_, _) => OnProjectChanged();
        _undo.StateChanged += (_, _) => UpdateCommandStates();

        Timeline.Host = this;
        Timeline.FilmstripProvider = id => _filmstrips.GetValueOrDefault(id);
        // video clips ask with their source id → waveform of the clip's own sound (without voice-track streams);
        // voice clips ask with "source#aN" → exactly that stream; music asks with its source id
        Timeline.WaveformProvider = key => _waveforms.GetValueOrDefault(ResolveWaveKey(key));
        Timeline.SelectionChanged += (_, _) => SetSelection(Timeline.SelectedItem);
        Timeline.UserSeeked += (_, _) => { if (_playing) PausePlayback(); };

        DependencyPropertyDescriptor.FromProperty(TimelineControl.PlayheadProperty, typeof(TimelineControl))
            .AddValueChanged(Timeline, (_, _) => OnPlayheadChanged());
        DependencyPropertyDescriptor.FromProperty(TimelineControl.PixelsPerSecondProperty, typeof(TimelineControl))
            .AddValueChanged(Timeline, (_, _) => SyncZoomSlider());
        DependencyPropertyDescriptor.FromProperty(PreviewCanvas.SelectedItemProperty, typeof(PreviewCanvas))
            .AddValueChanged(Preview, (_, _) => SetSelection(Preview.SelectedItem));
        Preview.EditTextRequested += (_, clip) => { SetSelection(clip); FocusTextEditor(); };
        Preview.DraftFactory = CreateShapeDraft;
        Preview.ShapeDrawn += (_, shape) => AddDrawnShape(shape);
        Preview.DrawModeChanged += (_, _) => UpdateDrawHint();

        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
        _autosaveTimer.Tick += (_, _) => AutosaveNow();
        _autosaveTimer.Start();
        Loaded += async (_, _) =>
        {
            Timeline.ZoomToFit();
            SyncZoomSlider();
            await OfferRecoveryAsync();
            // opened via file association / "Open with"
            if (App.StartupFile is { } file)
            {
                if (file.EndsWith(AppInfo.ProjectExtension, StringComparison.OrdinalIgnoreCase)) OpenProject(file);
                else _ = AddVideoFilesAsync(new[] { file });
            }
        };

        InitRecordOptions();
        UpdateFfmpegStatus();
        LoadProject(new Project(), null);
        RefreshRecentProjects();
        _initializing = false;
    }

    // =====================================================================
    //  Project handling
    // =====================================================================

    private void LoadProject(Project p, string? path)
    {
        PausePlayback();
        _project = p;
        _projectPath = path;
        _project.ResolveReferences();
        _undo.Reset(p);
        Timeline.Project = p;
        Preview.Project = p;
        Timeline.Playhead = 0;
        SetSelection(null);
        OnProjectChanged();
        _dirty = false;
        UpdateTitle();
        Dispatcher.BeginInvoke(new Action(Timeline.ZoomToFit), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Called by the undo manager with the restored snapshot.</summary>
    private void RestoreProject(Project p)
    {
        var selectedId = SelectedId();
        _project = p;
        Timeline.Project = p;
        Preview.Project = p;
        _project.ResolveReferences();
        SetSelection(selectedId != null ? FindById(selectedId) : null);
    }

    private string? SelectedId() => _selected switch
    {
        VideoClip v => v.Id,
        TextClip t => t.Id,
        ShapeClip sh => sh.Id,
        VoiceClip vc => vc.Id,
        CameraClip cc => cc.Id,
        ZoomClip z => z.Id,
        ChapterMarker m => m.Id,
        AudioClip a => a.Id,
        _ => null,
    };

    private object? FindById(string id) =>
        (object?)_project.VideoClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.TextClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.ShapeClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.VoiceClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.CameraClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.ZoomClips.FirstOrDefault(c => c.Id == id)
        ?? (object?)_project.Markers.FirstOrDefault(c => c.Id == id)
        ?? _project.AudioClips.FirstOrDefault(c => c.Id == id);

    private bool ContainsItem(object item) => item switch
    {
        VideoClip v => _project.VideoClips.Contains(v),
        TextClip t => _project.TextClips.Contains(t),
        ShapeClip sh => _project.ShapeClips.Contains(sh),
        VoiceClip vc => _project.VoiceClips.Contains(vc),
        CameraClip cc => _project.CameraClips.Contains(cc),
        ZoomClip z => _project.ZoomClips.Contains(z),
        ChapterMarker m => _project.Markers.Contains(m),
        AudioClip a => _project.AudioClips.Contains(a),
        _ => false,
    };

    // a flag instead of comparing JSON: comparing would commit pending undo steps on every keystroke
    private bool IsDirty => _dirty && !_project.IsEmpty;

    private void OnProjectChanged()
    {
        if (_inProjectChanged) return;
        _inProjectChanged = true;
        _dirty = true;
        try
        {
            _project.ResolveReferences();
            if (_selected != null && !ContainsItem(_selected)) SetSelection(null);
            // while the voice is played live, changing its enhancement does not stop playback – it is heard immediately
            bool liveFxChange = _liveActive && _undo.LastChangedItem is VoiceClip && _undo.LastChangedProperty == nameof(VoiceClip.Enhance);
            if (liveFxChange) ScheduleLiveRestart();
            else if (_playing) PausePlayback();
            SyncVoiceWindowClip();

            double end = TimelineMath.ContentEnd(_project);
            if (Timeline.Playhead > end) Timeline.Playhead = end;

            StageGrid.Width = Math.Max(16, _project.OutputWidth > 0 ? _project.OutputWidth : 1280);
            StageGrid.Height = Math.Max(16, _project.OutputHeight > 0 ? _project.OutputHeight : 720);
            bool empty = _project.VideoClips.Count == 0;
            if (empty && EmptyState.Visibility != Visibility.Visible) RefreshRecentProjects();
            EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

            Timeline.Refresh();
            Preview.Refresh();
            EnsureMediaCaches();
            if (!_playing) RequestFrame();
            UpdateTime();
            if (_selected == null)
            {
                if (PropertiesHost.Content is ProjectSummary ps && ps.Project == _project) ps.Refresh();
                else PropertiesHost.Content = new ProjectSummary(_project);
            }
            UpdateTitle();
            UpdateCommandStates();
        }
        finally { _inProjectChanged = false; }
    }

    private void UpdateTitle()
    {
        var name = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : L.T("Untitled");
        Title = $"{name}{(IsDirty ? " •" : "")} – {AppInfo.Title}";
    }

    // =====================================================================
    //  Title bar and language
    // =====================================================================

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    /// <summary>
    /// A maximized window with its own chrome reaches past the screen edge by the resize frame;
    /// the margin keeps the content (and the title bar buttons) on screen.
    /// </summary>
    private void UpdateWindowChrome()
    {
        bool max = WindowState == WindowState.Maximized;
        if (max)
        {
            var frame = SystemParameters.WindowResizeBorderThickness;
            double padded = Native.NativeMethods.PaddedBorderWidth(this);
            WindowRoot.Margin = new Thickness(frame.Left + padded, frame.Top + padded, frame.Right + padded, frame.Bottom + padded);
        }
        else WindowRoot.Margin = new Thickness(0);
        MaximizeButton.Content = max ? "\uE923" : "\uE922";
        Controls.Super.SetCaption(MaximizeButton, L.T(max ? L.T("Restore") : L.T("Maximize")));
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        L.Instance.Language = L.Instance.IsGerman ? L.English : L.German;
        AppSettings.Current.Language = L.Instance.Language;
        AppSettings.Current.Save();
    }

    private void UpdateLanguageButton() => LanguageText.Text = L.Instance.IsGerman ? "DE" : "EN";

    /// <summary>Texts built in code follow the new language: title, panels, timeline, status line.</summary>
    private void OnLanguageChanged()
    {
        UpdateLanguageButton();
        UpdateTitle();
        UpdateWindowChrome();
        Timeline.InvalidateVisual();
        Preview.InvalidateVisual();
        var content = PropertiesHost.Content;
        PropertiesHost.Content = null;
        PropertiesHost.Content = content;
        if (content is ProjectSummary summary) summary.Refresh();
        StatusText.Text = L.T("Ready");
        RefreshRecentProjects();
        UpdateWorkFolderDisplay();
    }

    private void UpdateCommandStates()
    {
        UndoButton.IsEnabled = _undo.CanUndo;
        RedoButton.IsEnabled = _undo.CanRedo;
        ResetAutomationButton.IsEnabled = _project.MusicAutomation.Count > 0;
        AutoLevelButton.IsEnabled = !_autoLevelBusy && _project.VoiceClips.Count > 0 && _project.AudioClips.Count > 0;
        CameraMuteButton.IsEnabled = _project.CameraClips.Count > 0;
        VoiceEnhanceButton.IsEnabled = _project.VoiceClips.Count > 0;
        // crossed-out camera while muted
        CameraMuteGlyph.Text = _project.CameraMuted ? "\uE74F" : "\uE714";
        CameraMuteGlyph.Foreground = _project.CameraMuted ? (Brush)FindResource("RecordBrush") : (Brush)FindResource("TextBrush");
    }

    private void CameraMute_Click(object sender, RoutedEventArgs e)
    {
        _project.CameraMuted = !_project.CameraMuted;
        StatusText.Text = _project.CameraMuted
            ? L.T("Camera track muted – the overlay is not shown in the preview and not exported.")
            : L.T("Camera track on – the overlay is shown again.");
    }

    // ---------------- text style memory ----------------

    private TextClip? _watchedText;

    /// <summary>Follows the selected text box: every change of its settings becomes the style for the next one.</summary>
    private void WatchTextStyle(TextClip? clip)
    {
        if (_watchedText != null) _watchedText.PropertyChanged -= OnWatchedTextChanged;
        _watchedText = clip;
        if (clip != null) clip.PropertyChanged += OnWatchedTextChanged;
    }

    private void OnWatchedTextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is TextClip t && e.PropertyName != null && TextStyle.StyleProperties.Contains(e.PropertyName))
            RememberTextStyle(t);
    }

    private void RememberTextStyle(TextClip clip)
    {
        var style = TextStyle.From(clip);
        if (!style.SameAs(_project.LastTextStyle)) _project.LastTextStyle = style;
    }

    // ---------------- camera style memory ----------------

    private CameraClip? _watchedCamera;
    private static readonly HashSet<string> CameraStyleProperties =
    [
        nameof(CameraClip.X), nameof(CameraClip.Y), nameof(CameraClip.Width), nameof(CameraClip.Shape), nameof(CameraClip.Zoom),
        nameof(CameraClip.Mirror), nameof(CameraClip.BorderWidth), nameof(CameraClip.BorderColor), nameof(CameraClip.FadeIn), nameof(CameraClip.FadeOut),
        nameof(CameraClip.Background), nameof(CameraClip.BackgroundColor), nameof(CameraClip.BackgroundBlur),
    ];

    /// <summary>Follows the selected camera part: its placement and look become the default for the next recording.</summary>
    private void WatchCameraStyle(CameraClip? clip)
    {
        if (_watchedCamera != null) _watchedCamera.PropertyChanged -= OnWatchedCameraChanged;
        _watchedCamera = clip;
        if (clip != null) clip.PropertyChanged += OnWatchedCameraChanged;
    }

    private void OnWatchedCameraChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is CameraClip c && e.PropertyName != null && CameraStyleProperties.Contains(e.PropertyName))
        {
            var style = c.GetStyle();
            if (style != _project.LastCameraStyle) _project.LastCameraStyle = style;
        }
    }

    public void ApplyCameraToAll(CameraClip source)
    {
        var style = source.GetStyle();
        int n = 0;
        foreach (var c in _project.CameraClips.Where(c => c != source)) { c.ApplyStyle(style); n++; }
        _project.LastCameraStyle = style;
        StatusText.Text = n == 0 ? L.T("There is only this one camera part.") : L.F("Position, size and look applied to {0} other camera part(s).", n);
    }

    private void CameraApplyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is CameraClip c) ApplyCameraToAll(c);
    }

    /// <summary>Quick positions of the overlay: the four corners with a small margin.</summary>
    private void CameraCorner_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not CameraClip c || sender is not FrameworkElement { Tag: string corner }) return;
        double W = _project.OutputWidth, H = _project.OutputHeight, m = Math.Round(W * 0.025);
        c.X = corner.Contains('L') ? m : W - c.Width - m;
        c.Y = corner.Contains('T') ? m : H - c.Height - m;
    }

    private void CameraSyncReset_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is CameraClip c && _project.FindSource(c.SourceId) is { } src) src.CameraSync = 0;
    }

    // ---------------- shape style memory + drawing ----------------

    private ShapeClip? _watchedShape;
    private double _shapeDrawStart;

    private void WatchShapeStyle(ShapeClip? clip)
    {
        if (_watchedShape != null) _watchedShape.PropertyChanged -= OnWatchedShapeChanged;
        _watchedShape = clip;
        if (clip != null) clip.PropertyChanged += OnWatchedShapeChanged;
    }

    private void OnWatchedShapeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ShapeClip sh && e.PropertyName != null && ShapeStyle.StyleProperties.Contains(e.PropertyName))
            RememberShapeStyle(sh);
    }

    private void RememberShapeStyle(ShapeClip clip)
    {
        var style = ShapeStyle.From(clip);
        if (!style.SameAs(_project.LastShapeStyle)) _project.LastShapeStyle = style;
    }

    /// <summary>A new, not yet added shape with the remembered look (or sensible defaults).</summary>
    private ShapeClip CreateShapeDraft(ShapeKind kind)
    {
        double scale = Math.Max(0.5, _project.OutputHeight / 1080.0); // defaults fit the video size
        var clip = new ShapeClip
        {
            Kind = kind,
            StrokeThickness = Math.Round(6 * scale),
            CornerRadius = Math.Round(10 * scale),
        };
        if (clip.IsSpotlight)
        {
            clip.FillColor = "#A6000000";      // darkened surroundings
            clip.StrokeColor = "#E6FFFFFF";
            clip.StrokeThickness = Math.Round(2 * scale);
            clip.Shadow = false;
            clip.FadeIn = clip.FadeOut = 0.35;
        }
        _project.LastShapeStyle?.ApplyTo(clip);
        return clip;
    }

    /// <summary>Starts draw mode: the user drags the figure in the preview at this point in time.</summary>
    public void AddShapeAt(double time, ShapeKind kind)
    {
        if (_project.OutputWidth <= 0)
        {
            MessageBox.Show(this, L.T("Please record or import a video first – shapes are drawn on top of the video."), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PausePlayback();
        ShowPlayer(false);
        _shapeDrawStart = Math.Max(0, time);
        Timeline.Playhead = _shapeDrawStart;
        SetSelection(null);
        Preview.BeginDraw(kind);
    }

    private void AddDrawnShape(ShapeClip shape)
    {
        shape.Start = _shapeDrawStart;
        shape.Duration = _project.LastShapeStyle?.Duration ?? 3;
        _project.ShapeClips.Add(shape);
        if (_project.LastShapeStyle == null) RememberShapeStyle(shape);
        SetSelection(shape);
        StatusText.Text = L.F("{0} added – drag it or its handles in the preview, adjust colours on the right.", shape.KindName);
        if (shape.IsImage && string.IsNullOrEmpty(shape.ImagePath))
            Dispatcher.BeginInvoke(new Action(() => BrowseShapeImage_Click(this, new RoutedEventArgs())), System.Windows.Threading.DispatcherPriority.Background);
        else if (shape.IsCensor)
            StatusText.Text = L.F("{0} area added – everything inside is hidden in the video. Strength on the right.", shape.KindName);
    }

    private void UpdateDrawHint()
    {
        if (Preview.DrawKind is ShapeKind kind)
        {
            var info = ShapeCatalog.Get(kind);
            string shift = kind is ShapeKind.Line or ShapeKind.Arrow or ShapeKind.DoubleArrow ? L.T("Shift = 45° steps") : L.T("Shift = square / circle");
            DrawHintText.Text = L.F("Drag in the preview to draw the {0}  ·  click = default size  ·  {1}  ·  Esc = cancel", L.Instance.IsGerman ? info.DisplayName : info.DisplayName.ToLowerInvariant(), shift);
            DrawHint.Visibility = Visibility.Visible;
        }
        else DrawHint.Visibility = Visibility.Collapsed;
    }

    private void ShapeMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = Controls.ShapeMenu.Menu((UIElement)sender, k => AddShapeAt(Timeline.Playhead, k));
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetSelection(object? item)
    {
        if (_selecting || ReferenceEquals(item, _selected)) return;
        _selecting = true;
        try
        {
            bool zoomEdit = item is ZoomClip || _selected is ZoomClip;
            _selected = item;
            WatchTextStyle(item as TextClip);
            WatchShapeStyle(item as ShapeClip);
            WatchCameraStyle(item as CameraClip);
            if (item is VoiceClip selectedVoice && _voiceWindow != null) _voiceWindow.SetClip(selectedVoice, VoiceInfo(selectedVoice));
            Timeline.SelectedItem = item;
            Preview.SelectedItem = item;
            PropertiesHost.Content = item ?? new ProjectSummary(_project);
            Timeline.InvalidateVisual();
            Preview.Refresh();

            // jump to a selected text box if it isn't visible at the playhead, so it can be edited in the preview
            if (item is TextClip t && (Timeline.Playhead < t.Start || Timeline.Playhead >= t.End))
                Timeline.Playhead = t.Start + Math.Min(t.Duration / 2, Math.Max(t.FadeIn, 0.1));
            if (item is ShapeClip sh && (Timeline.Playhead < sh.Start || Timeline.Playhead >= sh.End))
                Timeline.Playhead = sh.Start + Math.Min(sh.Duration / 2, Math.Max(sh.FadeIn, 0.1));
            // a camera part: show it in the preview so the overlay can be placed there
            if (item is CameraClip cam)
            {
                var segs = CameraMath.Layout(_project, TimelineMath.Layout(_project.VideoClips)).Where(x => x.Camera == cam).ToList();
                if (segs.Count > 0 && !segs.Any(x => Timeline.Playhead >= x.Start && Timeline.Playhead < x.End))
                    Timeline.Playhead = segs[0].Start + Math.Min(segs[0].Duration / 2, Math.Max(cam.FadeIn, 0.1) + 0.05);
            }
            // a zoom: show the whole frame with the zoom window (re-render the preview without the zoom)
            if (item is ZoomClip zc && (Timeline.Playhead < zc.Start || Timeline.Playhead >= zc.End))
                Timeline.Playhead = zc.Start + zc.Duration / 2;
            if (zoomEdit && !_playing) RequestFrame();
        }
        finally { _selecting = false; }
    }

    // =====================================================================
    //  Media caches (filmstrips + waveforms)
    // =====================================================================

    /// <summary>Indices of the audio streams that belong to the video clip's own sound.</summary>
    private static List<int> ClipSoundStreams(MediaSource s) =>
        Enumerable.Range(0, s.AudioStreams.Count).Where(i => !s.AudioStreams[i].SeparateTrack).ToList();

    /// <summary>Cache key of the clip-sound waveform – includes the stream set, so it changes when the mic moves to the voice track.</summary>
    private static string ClipSoundKey(MediaSource s) => $"{s.Id}#clip{string.Join(",", ClipSoundStreams(s))}";

    private string ResolveWaveKey(string key)
    {
        if (key.Contains('#')) return key;
        var src = _project.FindSource(key);
        return src is { Kind: MediaKind.Video } ? ClipSoundKey(src) : key;
    }

    private void EnsureMediaCaches()
    {
        foreach (var s in _project.Sources)
        {
            if (!File.Exists(s.Path)) continue;
            if (s.Kind == MediaKind.Audio)
            {
                RequestWaveform(s, s.Id, null);
                continue;
            }
            // video: filmstrip, waveform of the clip sound, one waveform per voice-track stream
            if (!_filmstrips.ContainsKey(s.Id) && _loadingMedia.Add("f:" + s.Id))
                _ = LoadFilmstripAsync(s);
            if (s.HasCamera && File.Exists(s.CameraPath) && !_filmstrips.ContainsKey(TimelineControl.CameraStripKey(s.Id))
                && _loadingMedia.Add("fc:" + s.Id))
                _ = LoadCameraFilmstripAsync(s);
            var clipStreams = ClipSoundStreams(s);
            if (clipStreams.Count > 0) RequestWaveform(s, ClipSoundKey(s), clipStreams);
            for (int k = 0; k < s.AudioStreams.Count; k++)
                if (s.AudioStreams[k].SeparateTrack) RequestWaveform(s, VoiceClip.WaveKey(s.Id, k), new[] { k });
        }
    }

    private void RequestWaveform(MediaSource s, string key, IReadOnlyList<int>? streams)
    {
        if (_waveforms.ContainsKey(key) || !_loadingMedia.Add("w:" + key)) return;
        _ = LoadWaveformAsync(s, key, streams);
    }

    private async Task LoadFilmstripAsync(MediaSource s)
    {
        try
        {
            _filmstrips[s.Id] = await MediaCache.CreateFilmstripAsync(s.Id, s.Path, s.Duration);
            Timeline.InvalidateVisual();
        }
        catch (Exception ex)
        {
            StatusText.Text = L.F("Could not create preview images for {0}: {1}", s.DisplayName, ex.Message);
        }
    }

    private async Task LoadCameraFilmstripAsync(MediaSource s)
    {
        try
        {
            _filmstrips[TimelineControl.CameraStripKey(s.Id)] = await MediaCache.CreateFilmstripAsync("cam_" + s.Id, s.CameraPath!, s.CameraDuration);
            Timeline.InvalidateVisual();
        }
        catch (Exception ex)
        {
            StatusText.Text = L.F("Could not create camera preview images for {0}: {1}", s.DisplayName, ex.Message);
        }
    }

    private async Task LoadWaveformAsync(MediaSource s, string key, IReadOnlyList<int>? streams)
    {
        try
        {
            _waveforms[key] = await MediaCache.CreateWaveformAsync(s.Path, streams);
            Timeline.InvalidateVisual();
        }
        catch (Exception ex)
        {
            StatusText.Text = L.F("Could not create preview images for {0}: {1}", s.DisplayName, ex.Message);
        }
    }

    // =====================================================================
    //  Preview frame + time display
    // =====================================================================

    private void OnPlayheadChanged()
    {
        Preview.Time = Timeline.Playhead;
        UpdateTime();
        if (!_playing) RequestFrame();
    }

    private void UpdateTime()
    {
        double total = TimelineMath.OutputDuration(_project);
        TimeText.Text = $"{TimelineControl.FormatTime(Timeline.Playhead, true)} / {TimelineControl.FormatTime(total, true)}";
    }

    /// <summary>Shows the frame at the playhead. Requests are coalesced while FFmpeg is busy.</summary>
    private async void RequestFrame()
    {
        if (_frameBusy) { _framePending = true; return; }
        _frameBusy = true;
        try
        {
            do
            {
                _framePending = false;
                var layout = TimelineMath.Layout(_project.VideoClips);
                var (clip, srcTime) = TimelineMath.Locate(layout, Timeline.Playhead);
                await LoadCameraPicturesAsync(layout, Timeline.Playhead);
                if (clip?.Clip.IsBlack == true)
                {
                    // black / colour clip: nothing to load – the canvas paints the colour
                    FrameImage.Source = null;
                    FrameImage.RenderTransform = Transform.Identity;
                    Preview.SetBase(null, default, ZoomState.None,
                        clip.Clip.IsPlainBlack ? null : new SolidColorBrush(TextBoxRenderer.ParseColor(clip.Clip.Color, Colors.Black)));
                    PreviewModeText.Text = clip.Clip.IsPlainBlack ? L.T("Black clip") : L.T("Color clip");
                    if (_hidePlayerOnNextFrame) { _hidePlayerOnNextFrame = false; ShowPlayer(false); }
                    continue;
                }
                var src = clip != null ? _project.FindSource(clip.Clip.SourceId) : null;
                if (src == null || !File.Exists(src.Path) || !Ffmpeg.IsAvailable)
                {
                    FrameImage.Source = null;
                    Preview.SetBase(null, default, ZoomState.None, null);
                    PreviewModeText.Text = "";
                    continue;
                }
                int maxW = Math.Clamp(_project.OutputWidth > 0 ? _project.OutputWidth : 1280, 320, 1920);
                var bmp = await _grabber.GetFrameAsync(src.Path, srcTime, maxW, CancellationToken.None);
                FrameImage.Source = bmp;
                ApplyPreviewZoom(bmp);
                PreviewModeText.Text = clip!.TransitionIn > 0 && Timeline.Playhead < clip.Start + clip.TransitionIn
                    ? L.T("Transitions are shown during playback")
                    : L.T("Edit mode – text boxes can be moved here");
                if (_hidePlayerOnNextFrame) { _hidePlayerOnNextFrame = false; ShowPlayer(false); }
            } while (_framePending);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("Preview error: ") + ex.Message;
        }
        finally { _frameBusy = false; }
    }

    /// <summary>
    /// Shows the frame with the zoom of the zoom track (not while a zoom is selected: then the whole frame is shown with the
    /// zoom window on top, so it can be placed) and tells the canvas where the frame lies (for blur / pixelate).
    /// </summary>
    private void ApplyPreviewZoom(BitmapSource? frame)
    {
        double W = Math.Max(2, _project.OutputWidth), H = Math.Max(2, _project.OutputHeight);
        var rect = new Rect(0, 0, W, H);
        if (frame != null && frame.PixelWidth > 0 && frame.PixelHeight > 0)
        {
            double s = Math.Min(W / frame.PixelWidth, H / frame.PixelHeight);
            rect = new Rect((W - frame.PixelWidth * s) / 2, (H - frame.PixelHeight * s) / 2, frame.PixelWidth * s, frame.PixelHeight * s);
        }
        var zoom = _selected is ZoomClip ? ZoomState.None : ZoomMath.At(_project, Timeline.Playhead);
        FrameImage.RenderTransform = zoom.IsZoomed ? new MatrixTransform(zoom.Matrix) : Transform.Identity;
        Preview.SetBase(frame, rect, zoom, null);
    }

    /// <summary>Loads the camera pictures of all camera clips at time t (also hidden ones – they can still be placed).</summary>
    private async Task LoadCameraPicturesAsync(IList<VideoClipLayout> layout, double t)
    {
        var pictures = new Dictionary<CameraClip, (BitmapSource? Picture, BitmapSource? Mask)>();
        if (_project.CameraClips.Count > 0 && Ffmpeg.IsAvailable)
        {
            foreach (var seg in CameraMath.Layout(_project, layout).Where(x => t >= x.Start && t < x.End))
            {
                var src = _project.FindSource(seg.Camera.SourceId);
                if (src?.CameraPath == null || !File.Exists(src.CameraPath)) continue;
                int maxW = Math.Clamp(src.CameraWidth > 0 ? src.CameraWidth : 1280, 160, 1280);
                var bmp = await _grabber.GetFrameAsync(src.CameraPath, seg.CamIn + (t - seg.Start), maxW, CancellationToken.None);
                BitmapSource? mask = null;
                if (seg.Camera.UsesMask && src.HasCameraMask)
                    mask = await _grabber.GetFrameAsync(src.CameraMaskPath!, seg.CamIn + (t - seg.Start), 640, CancellationToken.None);
                if (bmp != null) pictures[seg.Camera] = (bmp, mask);
            }
        }
        Preview.SetCameraPictures(pictures);
    }

    // =====================================================================
    //  Playback (renders a fast proxy of the real result, then plays it)
    // =====================================================================

    private async void Play_Click(object sender, RoutedEventArgs e) => await TogglePlaybackAsync();

    private async Task TogglePlaybackAsync()
    {
        if (_playing) { PausePlayback(); return; }
        await StartPlaybackAsync();
    }

    private async Task StartPlaybackAsync()
    {
        if (_project.VideoClips.Count == 0 || !EnsureFfmpeg()) return;
        Preview.CancelDraw();
        // voice-enhancement window open → the voice is played live, the preview video is rendered without it
        bool live = _voiceWindow != null && _project.VoiceClips.Count > 0;
        var json = _undo.CurrentJson;
        if (live) json = JsonWithoutVoice(json);
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(json)))[..16];

        if (key != _proxyKey || _proxyPath == null || !File.Exists(_proxyPath))
        {
            var path = Path.Combine(AppSettings.TempFolder, $"preview_{key}.mp4");
            double scale = Math.Min(1, 1280.0 / Math.Max(2, _project.OutputWidth));
            var options = new RenderSettings
            {
                OutputPath = path,
                // multiples of 8 are decoded reliably by every Windows H.264 decoder
                Width = Math.Max(16, (int)Math.Round(_project.OutputWidth * scale / 8) * 8),
                Height = Math.Max(16, (int)Math.Round(_project.OutputHeight * scale / 8) * 8),
                Preset = "ultrafast",
                Crf = 27,
                AudioBitrateK = 128,
                KeyframeInterval = Math.Max(1, _project.Fps / 2), // IDR frame every 0.5 s
                ExcludeVoice = live,
            };
            var ct = ShowBusy(L.T("Rendering preview…"));
            try
            {
                await RenderService.RenderAsync(_project, options, new Progress<double>(p => BusyProgress.Value = p), ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.T("The preview could not be rendered.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally { HideBusy(); }

            Player.Close(); // releases the old file
            Player.Source = null;
            DeleteProxy();
            _proxyPath = path;
            _proxyKey = key;
            _playerOpened = false;
        }

        double total = TimelineMath.OutputDuration(_project);
        double start = Timeline.Playhead >= total - 0.05 ? 0 : Timeline.Playhead;

        // 1) open the file PAUSED and wait until it is really open – seeking while the
        //    decoder is still starting up is what caused black / garbled first playback
        if (!_playerOpened)
        {
            _playerOpenTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Player.Source = new Uri(_proxyPath!);
            Player.Pause(); // with LoadedBehavior=Manual this opens the media without playing
            var finished = await Task.WhenAny(_playerOpenTcs.Task, Task.Delay(8000));
            if (finished != _playerOpenTcs.Task || !_playerOpenTcs.Task.Result)
            {
                if (finished != _playerOpenTcs.Task)
                    MessageBox.Show(this, L.T("The preview video could not be opened."), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        // 2) seek, then play – the edit frame stays visible until the video is actually running
        Player.Position = TimeSpan.FromSeconds(start);
        _playStartPosition = start;
        _playStartTime = DateTime.UtcNow;
        _waitingForFirstFrame = true;
        _playing = true;
        _hidePlayerOnNextFrame = false;
        PlayGlyph.Text = "\uE769";
        PreviewModeText.Text = live ? L.T("Playing – voice processed live") : L.T("Playing the final result");
        lock (_clockLock) _clockPos = double.NaN;
        Player.Play();
        _voiceWindow?.SetPlaying(true);
        _liveActive = live;
        if (live) StartLiveVoice(start);
        CompositionTarget.Rendering -= OnRenderingTick;
        CompositionTarget.Rendering += OnRenderingTick;
    }

    private void OnRenderingTick(object? sender, EventArgs e)
    {
        if (!_playing || !_playerOpened) return;
        double pos = Player.Position.TotalSeconds;
        if (_waitingForFirstFrame)
        {
            // show the player once it has decoded and advanced (or after a safety timeout)
            bool advanced = pos > _playStartPosition + 0.06;
            if (!advanced && (DateTime.UtcNow - _playStartTime).TotalSeconds < 1.5) return;
            _waitingForFirstFrame = false;
            ShowPlayer(true);
        }
        lock (_clockLock) { _clockPos = pos; _clockStamp = System.Diagnostics.Stopwatch.GetTimestamp(); }
        if (_liveActive) CheckLiveSync(pos);
        Timeline.Playhead = pos;
        Timeline.EnsureVisible(pos);
    }

    private void PausePlayback()
    {
        if (!_playing) return;
        _playing = false;
        _waitingForFirstFrame = false;
        CompositionTarget.Rendering -= OnRenderingTick;
        Player.Pause();
        _liveVoice.Stop();
        _liveActive = false;
        _voiceWindow?.SetPlaying(false);
        PlayGlyph.Text = "\uE768";
        // keep the paused video frame until the exact edit frame has been loaded
        _hidePlayerOnNextFrame = true;
        RequestFrame();
    }

    // =====================================================================
    //  Voice enhancement window + live voice
    // =====================================================================

    private void VoiceEnhance_Click(object sender, RoutedEventArgs e) => OpenVoiceEnhancement();

    private bool _liveFailureHooked;

    /// <summary>Shows why the processed voice cannot be played (instead of silence).</summary>
    private void OnLiveVoiceFailed(string message) => Dispatcher.BeginInvoke(() =>
    {
        var text = L.T("The processed voice could not be played: ") + message;
        StatusText.Text = text;
        _voiceWindow?.ShowError(text + L.T("  –  Bypass plays the original."));
    });

    private void OpenVoiceEnhancement()
    {
        if (!_liveFailureHooked) { _liveVoice.Failed += OnLiveVoiceFailed; _liveFailureHooked = true; }
        if (_project.VoiceClips.Count == 0)
        {
            StatusText.Text = L.T("There is no voice track yet – switch on 'Voice track' before recording or use 'Move mic to voice track' on a video clip.");
            return;
        }
        if (!EnsureFfmpeg()) return;
        // the running preview contains the processed voice – from now on it is played live
        if (_playing) PausePlayback();
        if (_voiceWindow == null)
        {
            var w = new VoiceEnhanceWindow { Owner = this, ProjectProvider = () => _project };
            w.PlayRequested += async (_, _) => await TogglePlaybackAsync();
            w.BypassChanged += (_, _) => ScheduleLiveRestart();
            w.SettingsChanged += (_, _) => ScheduleLiveRestart();
            w.ApplyAllRequested += (_, src) => ApplyVoiceEnhancementToAll(src);
            w.Closed += (_, _) =>
            {
                _voiceWindow = null;
                if (_playing) PausePlayback(); // the preview video has no voice – stop instead of playing silently
                Activate();
            };
            // next to the right edge of the editor, over the properties panel
            w.Left = Math.Max(SystemParameters.VirtualScreenLeft, Left + ActualWidth - w.Width - 30);
            w.Top = Math.Max(SystemParameters.VirtualScreenTop, Top + 70);
            w.Height = Math.Min(w.Height, Math.Max(420, ActualHeight - 100));
            _voiceWindow = w;
            w.Show();
        }
        else _voiceWindow.Activate();
        var target = TargetVoiceClip();
        _voiceWindow.SetClip(target, target != null ? VoiceInfo(target) : "");
        if (target != null && _selected != target) SetSelection(target);
    }

    /// <summary>The voice clip to edit: the selected one, else the one at the playhead, else the first.</summary>
    private VoiceClip? TargetVoiceClip()
    {
        if (_selected is VoiceClip vc) return vc;
        var segs = VoiceMath.Layout(_project, TimelineMath.Layout(_project.VideoClips));
        return segs.FirstOrDefault(s => Timeline.Playhead >= s.Start && Timeline.Playhead < s.End)?.Voice
               ?? segs.OrderBy(s => s.Start).FirstOrDefault()?.Voice ?? _project.VoiceClips.FirstOrDefault();
    }

    private string VoiceInfo(VoiceClip vc)
    {
        var segs = VoiceMath.Layout(_project, TimelineMath.Layout(_project.VideoClips)).OrderBy(s => s.Start).ToList();
        int i = segs.FindIndex(s => s.Voice == vc);
        if (i < 0) return L.F("Voice clip ({0}) – currently not on the timeline", vc.SourceName);
        var s = segs[i];
        return L.F("Voice part {0} of {1}  ·  {2} – {3}", i + 1, segs.Count, TimelineControl.FormatTime(s.Start, true), TimelineControl.FormatTime(s.End, true));
    }

    /// <summary>After undo / redo the clip objects are new: the window follows the clip with the same id.</summary>
    private void SyncVoiceWindowClip()
    {
        if (_voiceWindow?.Clip is not { } shown) return;
        if (_project.VoiceClips.Contains(shown)) return;
        var same = _project.VoiceClips.FirstOrDefault(v => v.Id == shown.Id) ?? TargetVoiceClip();
        _voiceWindow.SetClip(same, same != null ? VoiceInfo(same) : "");
    }

    private void ApplyVoiceEnhancementToAll(VoiceClip source)
    {
        if (source.Enhance == null) return;
        int n = 0;
        foreach (var v in _project.VoiceClips.Where(v => v != source))
        {
            v.Enhance = source.Enhance.Clone();
            n++;
        }
        StatusText.Text = n == 0 ? L.T("There is only this one voice clip.") : L.F("Voice enhancement copied to {0} other voice clip(s).", n);
    }

    /// <summary>Project JSON without the voice processing – the key of a preview video that contains no voice.</summary>
    private static string JsonWithoutVoice(string json)
    {
        var p = Project.FromJson(json);
        foreach (var v in p.VoiceClips) v.Enhance = null;
        return p.ToJson() + "|no-voice";
    }

    /// <summary>Video position estimated from the last frame tick (called from the live voice thread).</summary>
    private double VideoClock()
    {
        lock (_clockLock)
        {
            if (double.IsNaN(_clockPos)) return double.NegativeInfinity; // the video has not started yet
            return _clockPos + System.Diagnostics.Stopwatch.GetElapsedTime(_clockStamp).TotalSeconds;
        }
    }

    private void StartLiveVoice(double at)
    {
        _liveStartAt = at;
        _lastLiveCheck = DateTime.UtcNow;
        try { _liveVoice.Start(_project, at, _voiceWindow?.IsBypass == true, VideoClock); }
        catch (Exception ex) { StatusText.Text = L.T("Live voice preview failed: ") + ex.Message; }
    }

    /// <summary>Restarts the live voice a moment ahead of the picture (FFmpeg needs a little time to start).</summary>
    private void RestartLiveVoice()
    {
        if (!_playing || !_liveActive) return;
        double pos = Player.Position.TotalSeconds;
        StartLiveVoice(pos + 0.2);
    }

    private void ScheduleLiveRestart()
    {
        if (!_liveActive) return;
        if (_liveRestartTimer == null)
        {
            _liveRestartTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _liveRestartTimer.Tick += (_, _) => { _liveRestartTimer!.Stop(); RestartLiveVoice(); };
        }
        _liveRestartTimer.Stop();
        _liveRestartTimer.Start();
    }

    /// <summary>Keeps the live voice in step with the picture (both run on their own clocks).</summary>
    private void CheckLiveSync(double videoPos)
    {
        if ((DateTime.UtcNow - _lastLiveCheck).TotalSeconds < 0.5 || videoPos < _liveStartAt + 0.3) return;
        _lastLiveCheck = DateTime.UtcNow;
        if (!_liveVoice.IsRunning) return; // no more voice from here on
        double voicePos = _liveVoice.Position;
        if (!double.IsNaN(voicePos) && Math.Abs(voicePos - videoPos) > 0.12) StartLiveVoice(videoPos + 0.2);
    }

    private void ShowPlayer(bool show)
    {
        // Opacity instead of Visibility: a collapsed MediaElement may not render frames
        Player.Opacity = show ? 1 : 0;
        Preview.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        _playerOpened = true;
        _playerOpenTcs?.TrySetResult(true);
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        PausePlayback();
        Timeline.Playhead = TimelineMath.OutputDuration(_project);
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        _playerOpenTcs?.TrySetResult(false);
        _playerOpened = false;
        PausePlayback();
        ShowPlayer(false);
        MessageBox.Show(this, L.T("The preview could not be played: ") + e.ErrorException?.Message +
            L.T("\n\nOn Windows N editions please install the Media Feature Pack."), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void DeleteProxy()
    {
        if (_proxyPath == null) return;
        try { File.Delete(_proxyPath); } catch { /* still in use */ }
        _proxyPath = null;
        _proxyKey = null;
    }

    // ---------------- busy overlay ----------------

    private CancellationToken ShowBusy(string text, bool cancellable = true)
    {
        _busyCts?.Cancel();
        _busyCts = new CancellationTokenSource();
        BusyText.Text = text;
        BusyProgress.Value = 0;
        BusyProgress.IsIndeterminate = !cancellable;
        BusyCancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        BusyOverlay.Visibility = Visibility.Visible;
        return _busyCts.Token;
    }

    private void HideBusy()
    {
        BusyOverlay.Visibility = Visibility.Collapsed;
        BusyProgress.IsIndeterminate = false;
    }

    private void BusyCancel_Click(object sender, RoutedEventArgs e) => _busyCts?.Cancel();

    // =====================================================================
    //  Recording
    // =====================================================================

    private void InitRecordOptions()
    {
        var s = AppSettings.Current;
        RecordFpsBox.ItemsSource = new[] { 15, 24, 30, 60 };
        RecordFpsBox.SelectedItem = s.RecordFps is 15 or 24 or 30 or 60 ? s.RecordFps : 30;
        ShowCursorBox.IsChecked = s.ShowCursor;
        CountdownBox.IsChecked = s.Countdown;
        SystemAudioBox.IsChecked = s.RecordSystemAudio;
        RecordClicksBox.IsChecked = s.RecordClicks;
        SeparateCursorBox.IsChecked = s.SeparateCursor;
        RecordKeysBox.IsChecked = s.RecordKeys;
        RecordSpecialKeysBox.IsChecked = s.RecordSpecialKeys;
        RecordSpecialKeysBox.IsEnabled = s.RecordKeys;
        MicrophoneBox.IsChecked = s.RecordMicrophone;
        FillMicrophoneList();
    }

    private sealed record MicChoice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>Lists the active microphones (refreshed each time the options are opened).</summary>
    private void FillMicrophoneList()
    {
        bool init = _initializing;
        _initializing = true;
        try
        {
            var def = AudioDevices.DefaultCaptureDeviceName();
            var list = new List<MicChoice> { new(null, def != null ? L.F("Windows default ({0})", def) : L.T("Windows default")) };
            list.AddRange(AudioDevices.GetCaptureDevices().Select(d => new MicChoice(d.Id, d.Name)));
            MicrophoneDeviceBox.ItemsSource = list;
            MicrophoneDeviceBox.SelectedItem = list.FirstOrDefault(m => m.Id == AppSettings.Current.MicrophoneDeviceId) ?? list[0];
            MicrophoneDeviceBox.IsEnabled = MicrophoneBox.IsChecked == true;
        }
        finally { _initializing = init; }
    }

    // ---------------- camera ----------------

    private static string NoCameraItem => L.T("(no camera found)");
    private static readonly string[] CameraResolutions = ["Default", "640x480", "1280x720", "1920x1080"];
    private List<string> _cameras = new();

    private async Task FillCameraListAsync()
    {
        _cameras = await CameraDevices.ListAsync();
        bool init = _initializing;
        _initializing = true;
        try
        {
            var s = AppSettings.Current;
            CameraDeviceBox.ItemsSource = _cameras.Count > 0 ? _cameras : new List<string> { NoCameraItem };
            CameraDeviceBox.SelectedItem = _cameras.Contains(s.CameraDevice ?? "") ? s.CameraDevice : (_cameras.Count > 0 ? _cameras[0] : NoCameraItem);
            CameraDeviceBox.IsEnabled = CameraTestButton.IsEnabled = CameraResolutionBox.IsEnabled = _cameras.Count > 0;
            CameraResolutionBox.ItemsSource = CameraResolutions;
            CameraResolutionBox.SelectedItem = CameraResolutions.Contains(s.CameraResolution) ? s.CameraResolution : "1280x720";
        }
        finally { _initializing = init; }
    }

    /// <summary>The camera to use: the chosen one if it is connected, otherwise the first one found (null = none).</summary>
    private string? CurrentCamera() =>
        _cameras.Contains(AppSettings.Current.CameraDevice ?? "") ? AppSettings.Current.CameraDevice : _cameras.FirstOrDefault();

    private void CameraOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var s = AppSettings.Current;
        if (CameraDeviceBox.SelectedItem is string dev && dev != NoCameraItem) s.CameraDevice = dev;
        if (CameraResolutionBox.SelectedItem is string res) s.CameraResolution = res;
        s.Save();
    }

    private async void CameraTest_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentCamera() is not string cam) return;
        CameraTestButton.IsEnabled = false;
        CameraTestText.Text = L.T("Starting the camera…");
        try
        {
            var s = AppSettings.Current;
            var bmp = await CameraDevices.GrabTestFrameAsync(cam, s.CameraResolution, s.CameraFps);
            if (bmp == null)
            {
                CameraTestText.Text = L.T("No picture – is the camera used by another program?");
                CameraTestBorder.Visibility = Visibility.Collapsed;
                return;
            }
            CameraTestImage.Source = bmp;
            CameraTestBorder.Visibility = Visibility.Visible;
            CameraTestText.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight}";
        }
        catch (Exception ex) { CameraTestText.Text = ex.Message; }
        finally { CameraTestButton.IsEnabled = true; }
    }

    private void RecordOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var s = AppSettings.Current;
        if (RecordFpsBox.SelectedItem is int fps) s.RecordFps = fps;
        s.ShowCursor = ShowCursorBox.IsChecked == true;
        s.Countdown = CountdownBox.IsChecked == true;
        s.RecordSystemAudio = SystemAudioBox.IsChecked == true;
        s.RecordClicks = RecordClicksBox.IsChecked == true;
        s.SeparateCursor = SeparateCursorBox.IsChecked == true;
        s.RecordKeys = RecordKeysBox.IsChecked == true;
        s.RecordSpecialKeys = RecordSpecialKeysBox.IsChecked == true;
        RecordSpecialKeysBox.IsEnabled = s.RecordKeys;
        s.RecordMicrophone = MicrophoneBox.IsChecked == true;
        if (MicrophoneDeviceBox.SelectedItem is MicChoice mic) s.MicrophoneDeviceId = mic.Id;
        MicrophoneDeviceBox.IsEnabled = s.RecordMicrophone;
        s.Save();
    }

    private void RecordSettings_Click(object sender, RoutedEventArgs e)
    {
        FillMicrophoneList();
        UpdateWorkFolderDisplay();
        CameraTestText.Text = "";
        CameraTestBorder.Visibility = Visibility.Collapsed;
        RecordSettingsPopup.IsOpen = true;
        _ = FillCameraListAsync();
    }

    private async void Record_Click(object sender, RoutedEventArgs e) => await RecordAsync();

    private async Task RecordAsync()
    {
        if (!EnsureFfmpeg()) return;
        PausePlayback();
        var settings = AppSettings.Current;
        var previousState = WindowState;
        Hide();
        await Task.Delay(300); // let the window vanish before windows are enumerated / captured
        List<RecordedSegment>? segments = null;
        var warnings = new List<string>();
        try
        {
            // the area of the previous recording step is offered again (multi-step recordings)
            RegionSelector.SeparateVoice = settings.MicAsVoiceTrack;
            if (Ffmpeg.IsAvailable) _cameras = await CameraDevices.ListAsync();
            RegionSelector.CameraName = CurrentCamera();
            RegionSelector.RecordCamera = settings.RecordCamera;
            var region = await RegionSelector.SelectAsync(_lastRecordingArea);
            if (region is not Int32Rect r) return;
            _lastRecordingArea = r;
            bool voiceTrack = RegionSelector.SeparateVoice;
            if (voiceTrack != settings.MicAsVoiceTrack) { settings.MicAsVoiceTrack = voiceTrack; settings.Save(); }
            bool withCamera = RegionSelector.RecordCamera && RegionSelector.CameraName != null;
            if (RegionSelector.CameraName != null && RegionSelector.RecordCamera != settings.RecordCamera)
            {
                settings.RecordCamera = RegionSelector.RecordCamera;
                settings.Save();
            }
            var camera = withCamera ? new RecordingCamera(RegionSelector.CameraName!, settings.CameraResolution, settings.CameraFps) : null;

            // the voice-track option implies recording the microphone
            var audio = new RecordingAudio(settings.RecordSystemAudio, settings.RecordMicrophone || voiceTrack,
                                           settings.MicrophoneDeviceId, voiceTrack);
            var recorder = new ScreenCapture(r, settings.RecordFps, settings.ShowCursor, audio, settings.RecordClicks, camera)
            {
                RecordKeys = settings.RecordKeys,
                RecordSpecialKeys = settings.RecordSpecialKeys,
                SeparateCursor = settings.SeparateCursor,
            };
            var frame = new RecordingFrameWindow(recorder.Region);
            var bar = new RecordingToolbar(recorder, frame);
            frame.Show();
            bar.Show();
            try
            {
                if (settings.Countdown) await frame.CountdownAsync(3);
                if (!bar.Completion.IsCompleted)
                {
                    await recorder.StartSegmentAsync();
                    bar.OnRecordingStarted();
                    if (await bar.Completion) segments = recorder.Segments.ToList();
                }
                warnings.AddRange(recorder.Warnings);
            }
            catch
            {
                await recorder.DisposeAsync();
                throw;
            }
            finally
            {
                recorder.StopClickTracking();
                bar.Close();
                frame.Close();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, L.T("Recording failed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Show();
            WindowState = previousState == WindowState.Minimized ? WindowState.Normal : previousState;
            Activate();
        }

        if (segments is { Count: > 0 })
        {
            await AddVideoFilesAsync(segments.Select(sg => (sg.Path, (IReadOnlyList<AudioStreamInfo>?)sg.AudioStreams, sg.Camera)));
            Recovery.ClearJournal();
            AutosaveNow(); // the new recording is part of the project now – secure it right away
            if (warnings.Count > 0)
                MessageBox.Show(this, L.T("The recording was saved, but:\n\n") + string.Join("\n", warnings) +
                    L.T("\n\nCheck the audio devices and the camera in the recording options."), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = segments.Count == 1
                ? L.T("Recording added to the timeline.")
                : L.F("Recording added as {0} clips (one per pause).", segments.Count);
        }
    }

    // =====================================================================
    //  Import
    // =====================================================================

    private Task AddVideoFilesAsync(IEnumerable<string> files) =>
        AddVideoFilesAsync(files.Select(f => (f, (IReadOnlyList<AudioStreamInfo>?)null, (RecordedCamera?)null)));

    /// <param name="files">File plus its audio streams (null = detect: imported videos keep their original sound)
    /// and the camera file recorded with it.</param>
    private async Task AddVideoFilesAsync(IEnumerable<(string Path, IReadOnlyList<AudioStreamInfo>? Audio, RecordedCamera? Camera)> files)
    {
        if (!EnsureFfmpeg()) return;
        var list = files.ToList();
        bool wasEmpty = _project.VideoClips.Count == 0;
        double firstStart = TimelineMath.OutputDuration(_project);
        VideoClip? last = null;
        ShowBusy(L.T("Importing…"), cancellable: false);
        var problems = new List<string>();
        try
        {
            foreach (var (f, knownAudio, camera) in list)
            {
                try
                {
                    var info = await MediaProbe.ProbeAsync(f);
                    if (!info.HasVideo || info.Duration < TimelineMath.MinClipLength)
                    {
                        problems.Add(L.F("{0}: no usable video stream", Path.GetFileName(f)));
                        continue;
                    }
                    var src = new MediaSource { Kind = MediaKind.Video, Path = f, Duration = info.Duration, Width = info.Width, Height = info.Height };
                    src.Clicks = ScreenCapture.LoadClicks(f); // recorded mouse clicks (sidecar file), if any
                    var meta = ScreenCapture.LoadMeta(f);       // keyboard shortcuts and chapter markers
                    src.Keys = meta.Keys;
                    src.RecordedMarkers = meta.Markers;
                    if (File.Exists(ScreenCapture.CursorSidecarPath(f))) src.CursorPath = ScreenCapture.CursorSidecarPath(f);
                    if (knownAudio != null)
                        src.AudioStreams = knownAudio.Take(info.AudioStreamCount).ToList();
                    else
                        src.AudioStreams = Enumerable.Range(0, info.AudioStreamCount)
                            .Select(i => new AudioStreamInfo { Label = info.AudioStreamCount > 1 ? L.F("Original audio {0}", i + 1) : L.T("Original audio") })
                            .ToList();
                    if (camera != null) await AttachCameraAsync(src, camera, problems);
                    _project.Sources.Add(src);
                    if (_project.OutputWidth <= 0)
                    {
                        _project.OutputWidth = info.Width & ~1;
                        _project.OutputHeight = info.Height & ~1;
                    }
                    last = new VideoClip { SourceId = src.Id, In = 0, Out = Math.Round(info.Duration, 3) };
                    _project.VideoClips.Add(last);
                    // microphone recorded for the separate voice track → linked clip on the voice track
                    foreach (var voice in VoiceMath.CreateFor(last, src)) _project.VoiceClips.Add(voice);
                    // camera recorded with it → overlay on the camera track, placed like the last one
                    var style = _project.LastCameraStyle ?? CameraMath.DefaultStyle(_project.OutputWidth, _project.OutputHeight, src.CameraAspect);
                    if (CameraMath.CreateFor(last, src, style) is { } cam) _project.CameraClips.Add(cam);
                    // chapter markers set during the recording
                    if (src.RecordedMarkers.Count > 0)
                    {
                        var added = last;
                        double clipStart = TimelineMath.Layout(_project.VideoClips).First(x => x.Clip == added).Start;
                        foreach (var m in src.RecordedMarkers.Where(m => m < info.Duration))
                            _project.Markers.Add(new ChapterMarker { Time = clipStart + m, Title = L.F("Chapter {0}", _project.Markers.Count + 1) });
                    }
                }
                catch (Exception ex) { problems.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
        }
        finally { HideBusy(); }

        if (problems.Count > 0)
            MessageBox.Show(this, L.T("Some files could not be imported:\n\n") + string.Join("\n", problems), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        if (last == null) return;
        Timeline.Playhead = firstStart;
        SetSelection(last);
        if (wasEmpty) await Dispatcher.InvokeAsync(Timeline.ZoomToFit, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Reads size and length of the camera file of a recording and links it to the screen recording.</summary>
    private static async Task AttachCameraAsync(MediaSource src, RecordedCamera camera, List<string> problems)
    {
        try
        {
            var ci = await MediaProbe.ProbeAsync(camera.Path);
            if (!ci.HasVideo || ci.Duration < TimelineMath.MinClipLength)
            {
                problems.Add(L.F("{0}: the camera recording is empty", Path.GetFileName(camera.Path)));
                return;
            }
            src.CameraPath = camera.Path;
            src.CameraDevice = camera.Device;
            src.CameraOffset = camera.Offset;
            src.CameraDuration = ci.Duration;
            src.CameraWidth = ci.Width;
            src.CameraHeight = ci.Height;
        }
        catch (Exception ex) { problems.Add($"{Path.GetFileName(camera.Path)}: {ex.Message}"); }
    }

    private async Task AddMusicFilesAsync(IEnumerable<string> files, double time)
    {
        if (!EnsureFfmpeg()) return;
        AudioClip? last = null;
        var problems = new List<string>();
        ShowBusy(L.T("Importing music…"), cancellable: false);
        try
        {
            foreach (var f in files)
            {
                try
                {
                    var info = await MediaProbe.ProbeAsync(f);
                    if (!info.HasAudio || info.Duration < TimelineMath.MinClipLength)
                    {
                        problems.Add(L.F("{0}: no audio stream", Path.GetFileName(f)));
                        continue;
                    }
                    var (start, room) = FindFreeSlot(_project.AudioClips.Select(a => (a.Start, a.End)), time, 1.0);
                    double videoEnd = TimelineMath.OutputDuration(_project);
                    double dur = info.Duration;
                    if (videoEnd > start + 1) dur = Math.Min(dur, videoEnd - start);
                    dur = Math.Min(dur, room);

                    var src = new MediaSource { Kind = MediaKind.Audio, Path = f, Duration = info.Duration };
                    _project.Sources.Add(src);
                    last = new AudioClip
                    {
                        SourceId = src.Id, Start = start, In = 0, Duration = Math.Round(dur, 3),
                        Volume = 0.8, FadeIn = Math.Min(1, dur / 4), FadeOut = Math.Min(2, dur / 4),
                    };
                    _project.AudioClips.Add(last);
                    time = last.End;
                }
                catch (Exception ex) { problems.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
        }
        finally { HideBusy(); }

        if (problems.Count > 0)
            MessageBox.Show(this, L.T("Some files could not be imported:\n\n") + string.Join("\n", problems), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        if (last != null) SetSelection(last);
    }

    /// <summary>
    /// First start ≥ <paramref name="time"/> where nothing else is on the track,
    /// plus the free room until the next clip (∞ if none).
    /// </summary>
    private static (double Start, double Room) FindFreeSlot(IEnumerable<(double Start, double End)> clips, double time, double minRoom)
    {
        var sorted = clips.OrderBy(c => c.Start).ToList();
        double start = Math.Max(0, time);
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (var c in sorted)
            {
                if (start >= c.Start - 0.0005 && start < c.End - 0.0005) { start = c.End; moved = true; }
            }
            var next = sorted.Where(c => c.Start >= start - 0.0005).Select(c => c.Start).DefaultIfEmpty(double.MaxValue).Min();
            if (next - start < minRoom && next != double.MaxValue)
            {
                // too tight – continue after the blocking clip
                start = sorted.First(c => Math.Abs(c.Start - next) < 0.0005).End;
                moved = true;
            }
        }
        double room = sorted.Where(c => c.Start >= start - 0.0005).Select(c => c.Start).DefaultIfEmpty(double.MaxValue).Min() - start;
        return (start, room);
    }

    private void ImportVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = VideoFilter, Multiselect = true, Title = L.T("Import video") };
        if (dlg.ShowDialog(this) == true) _ = AddVideoFilesAsync(dlg.FileNames);
    }

    private void AddMusic_Click(object sender, RoutedEventArgs e) => AddMusicAt(Timeline.Playhead);

    private void AddText_Click(object sender, RoutedEventArgs e) => AddTextAt(Timeline.Playhead);

    // =====================================================================
    //  ITimelineHost
    // =====================================================================

    public void AddTextAt(double time)
    {
        if (_project.OutputWidth <= 0)
        {
            MessageBox.Show(this, L.T("Please record or import a video first – text boxes are placed on top of the video."), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var (start, room) = FindFreeSlot(_project.TextClips.Select(t => (t.Start, t.End)), time, 0.5);
        double W = _project.OutputWidth, H = _project.OutputHeight;
        // projects saved before this feature: use the last text box on the track as template
        var style = _project.LastTextStyle
                    ?? (_project.TextClips.Count > 0 ? TextStyle.From(_project.TextClips.OrderBy(t => t.Start).Last()) : null);
        var clip = new TextClip { Start = start, Text = L.T("Your text here") };
        if (style != null)
        {
            // same settings as the previous text box (size, position, colors, alignment, fades, duration)
            style.ApplyTo(clip, W, H);
            clip.Duration = Math.Round(Math.Min(style.Duration, room), 3);
        }
        else
        {
            // first text box of the project: lower-third default
            double boxH = Math.Round(H * 0.15), boxW = Math.Round(W * 0.8);
            clip.Duration = Math.Round(Math.Min(4, room), 3);
            clip.Width = boxW;
            clip.Height = boxH;
            clip.X = Math.Round((W - boxW) / 2);
            clip.Y = Math.Round(H - boxH - H * 0.06);
            clip.Padding = Math.Round(boxH * 0.14);
            clip.CornerRadius = Math.Round(boxH * 0.12);
        }
        _project.TextClips.Add(clip);
        // the template only changes when a text box is edited – a shortened duration (little room) must not become the new default
        if (_project.LastTextStyle == null) RememberTextStyle(clip);
        SetSelection(clip);
        FocusTextEditor();
    }

    public void AddMusicAt(double time)
    {
        var dlg = new OpenFileDialog { Filter = AudioFilter, Multiselect = true, Title = L.T("Add background music") };
        if (dlg.ShowDialog(this) == true) _ = AddMusicFilesAsync(dlg.FileNames, time);
    }

    public void SplitAtPlayhead()
    {
        double t = Timeline.Playhead;
        const double min = TimelineMath.MinClipLength;

        switch (_selected)
        {
            case TextClip tc when t > tc.Start + min && t < tc.End - min:
            {
                var second = tc.CloneWithNewId();
                double end = tc.End;
                tc.Duration = t - tc.Start;
                second.Start = t;
                second.Duration = end - t;
                _project.TextClips.Insert(_project.TextClips.IndexOf(tc) + 1, second);
                StatusText.Text = L.T("Text box split.");
                return;
            }
            case CameraClip cc:
            {
                var seg = CameraMath.Layout(_project, TimelineMath.Layout(_project.VideoClips))
                                    .FirstOrDefault(x => x.Camera == cc && t > x.Start + min && t < x.End - min);
                if (seg == null) { StatusText.Text = L.T("Move the playhead over the selected camera part to split it."); return; }
                double cut = Math.Round(seg.SrcIn + (t - seg.Start), 3);
                var second = cc.CloneWithNewId();
                cc.Out = cut;
                second.In = cut;
                _project.CameraClips.Insert(_project.CameraClips.IndexOf(cc) + 1, second);
                SetSelection(second);
                StatusText.Text = L.T("Camera split – move or resize the overlay of this part in the preview, or hide it (H).");
                return;
            }
            case VoiceClip vc:
            {
                var seg = VoiceMath.Layout(_project, TimelineMath.Layout(_project.VideoClips))
                                   .FirstOrDefault(x => x.Voice == vc && t > x.Start + min && t < x.End - min);
                if (seg == null) { StatusText.Text = L.T("Move the playhead over the selected voice part to split it."); return; }
                double cut = Math.Round(seg.SrcIn + (t - seg.Start), 3);
                var second = vc.CloneWithNewId();
                // a freely placed voice keeps its position: the second part starts later by the cut length
                if (vc.Offset is double voff) second.Offset = voff + (cut - vc.In);
                vc.Out = cut;
                second.In = cut;
                vc.FadeOut = second.FadeIn = 0.03; // tiny fades avoid clicks at the cut
                _project.VoiceClips.Insert(_project.VoiceClips.IndexOf(vc) + 1, second);
                SetSelection(second);
                StatusText.Text = L.T("Voice split – select a part and press Del to silence it. The video stays unchanged.");
                return;
            }
            case ShapeClip shc when t > shc.Start + min && t < shc.End - min:
            {
                var second = shc.CloneWithNewId();
                double end = shc.End;
                shc.Duration = t - shc.Start;
                shc.FadeOut = 0;          // seamless: no fade at the cut
                second.Start = t;
                second.Duration = end - t;
                second.FadeIn = 0;
                _project.ShapeClips.Insert(_project.ShapeClips.IndexOf(shc) + 1, second);
                StatusText.Text = L.T("Shape split – move the second part to make the figure jump to a new place.");
                return;
            }
            case AudioClip ac when t > ac.Start + min && t < ac.End - min:
            {
                double end = ac.End;
                var second = new AudioClip
                {
                    SourceId = ac.SourceId, Start = t, In = ac.In + (t - ac.Start), Duration = end - t,
                    Volume = ac.Volume, FadeIn = 0, FadeOut = ac.FadeOut,
                };
                ac.Duration = t - ac.Start;
                ac.FadeOut = 0;
                _project.AudioClips.Insert(_project.AudioClips.IndexOf(ac) + 1, second);
                StatusText.Text = L.T("Music clip split.");
                return;
            }
        }

        var layout = TimelineMath.Layout(_project.VideoClips);
        var target = layout.FirstOrDefault(l => l.Clip == _selected && t > l.Start && t < l.End)
                     ?? layout.LastOrDefault(l => t > l.Start && t < l.End);
        if (target == null) { StatusText.Text = L.T("Move the playhead over a clip to split it."); return; }

        var c = target.Clip;
        double srcT = Math.Round(c.In + (t - target.Start), 3);
        if (srcT - c.In < min || c.Out - srcT < min)
        {
            StatusText.Text = L.T("The playhead is too close to the edge of the clip.");
            return;
        }
        var part2 = new VideoClip
        {
            SourceId = c.SourceId, In = srcT, Out = c.Out, Transition = TransitionKind.None, TransitionDuration = c.TransitionDuration,
            Volume = c.Volume, MicVolume = c.MicVolume, IsBlack = c.IsBlack, Color = c.Color,
        };
        double oldOut = c.Out;
        c.Out = srcT;
        _project.VideoClips.Insert(_project.VideoClips.IndexOf(c) + 1, part2);
        // the voice of this clip is cut at the same place: its parts that reach into the second half
        // are linked to the new clip as well (each clip only plays the voice overlapping its own range)
        foreach (var voice in _project.VoiceClips.Where(v => v.VideoClipId == c.Id && v.IsSynced && v.Out > srcT && v.In < oldOut).ToList())
        {
            var copy = voice.CloneWithNewId();
            copy.VideoClipId = part2.Id;
            _project.VoiceClips.Add(copy);
        }
        // the camera is cut at the same place
        foreach (var cam in _project.CameraClips.Where(x => x.VideoClipId == c.Id && x.Out > srcT && x.In < oldOut).ToList())
        {
            var copy = cam.CloneWithNewId();
            copy.VideoClipId = part2.Id;
            _project.CameraClips.Insert(_project.CameraClips.IndexOf(cam) + 1, copy);
        }
        // freely placed voices (e.g. on a black clip) stay where they are on the timeline
        double cutLocal = srcT - target.Clip.In; // position of the cut, relative to the clip start
        foreach (var voice in _project.VoiceClips.Where(v => v.VideoClipId == c.Id && v.Offset != null).ToList())
        {
            double off = voice.Offset!.Value, len = voice.Out - voice.In;
            if (off >= cutLocal) { voice.VideoClipId = part2.Id; voice.Offset = off - cutLocal; }
            else if (off + len > cutLocal)
            {
                var copy = voice.CloneWithNewId();
                copy.VideoClipId = part2.Id;
                copy.Offset = off - cutLocal; // starts before part 2 – only the overlapping part is heard there
                _project.VoiceClips.Add(copy);
            }
        }
        SetSelection(part2);
        StatusText.Text = L.T("Clip split – drag the parts to reorder them or add a transition between them.");
    }

    public void DeleteSelected()
    {
        switch (_selected)
        {
            case VideoClip v:
                _project.VideoClips.Remove(v);
                // deleting the video also deletes its voice
                foreach (var voice in _project.VoiceClips.Where(x => x.VideoClipId == v.Id).ToList()) _project.VoiceClips.Remove(voice);
                foreach (var cam in _project.CameraClips.Where(x => x.VideoClipId == v.Id).ToList()) _project.CameraClips.Remove(cam);
                break;
            case VoiceClip vc: _project.VoiceClips.Remove(vc); break;
            case CameraClip cc: _project.CameraClips.Remove(cc); break;
            case ZoomClip z: _project.ZoomClips.Remove(z); break;
            case ChapterMarker m: _project.Markers.Remove(m); break;
            case TextClip t: _project.TextClips.Remove(t); break;
            case ShapeClip sh: _project.ShapeClips.Remove(sh); break;
            case AudioClip a: _project.AudioClips.Remove(a); break;
            default: return;
        }
        SetSelection(null);
    }

    public void DuplicateSelected()
    {
        if (_selected is ZoomClip zs)
        {
            var (zstart, zroom) = FindFreeSlot(_project.ZoomClips.Select(x => (x.Start, x.End)), zs.End, 0.8);
            var zcopy = zs.CloneWithNewId();
            zcopy.Start = zstart;
            zcopy.Duration = Math.Min(zs.Duration, zroom);
            _project.ZoomClips.Add(zcopy);
            SetSelection(zcopy);
            return;
        }
        if (_selected is ShapeClip sh)
        {
            // shapes may overlap: the copy appears at the same time, slightly offset so it is visible
            var dup = sh.CloneWithNewId();
            double off = Math.Max(12, _project.OutputHeight * 0.02);
            dup.SetPoints(sh.X1 + off, sh.Y1 + off, sh.X2 + off, sh.Y2 + off);
            _project.ShapeClips.Add(dup);
            SetSelection(dup);
            return;
        }
        if (_selected is not TextClip t) return;
        var copy = t.CloneWithNewId();
        var (start, room) = FindFreeSlot(_project.TextClips.Select(x => (x.Start, x.End)), t.End, 0.3);
        copy.Start = start;
        copy.Duration = Math.Min(t.Duration, room);
        _project.TextClips.Add(copy);
        SetSelection(copy);
    }

    // =====================================================================
    //  Zoom track + chapter markers
    // =====================================================================

    // =====================================================================
    //  Brand kit
    // =====================================================================

    private void Brand_Click(object sender, RoutedEventArgs e)
    {
        var w = new BrandWindow(AppSettings.Current.Brand, this) { Owner = this };
        w.ShowDialog();
        AppSettings.Current.Brand = w.Kit;
        AppSettings.Current.Save();
    }

    /// <summary>Moves everything that has its own timeline position (not linked to a clip) by <paramref name="by"/> seconds.</summary>
    private void ShiftTimeline(double by)
    {
        foreach (var t in _project.TextClips) t.Start += by;
        foreach (var s in _project.ShapeClips) s.Start += by;
        foreach (var a in _project.AudioClips) a.Start += by;
        foreach (var z in _project.ZoomClips) z.Start += by;
        foreach (var m in _project.Markers) m.Time += by;
        foreach (var p in _project.MusicAutomation) p.Time += by;
    }

    private TextClip BrandText(BrandKit kit, string text, double start, double duration, Rect box, TextHAlign align, string background)
    {
        var t = new TextClip
        {
            Start = start, Duration = duration, Text = text, X = box.X, Y = box.Y, Width = box.Width, Height = box.Height,
            Background = background, Foreground = kit.TextColor, HAlign = align, VAlign = TextVAlign.Center,
            FontFamily = kit.FontFamily, Bold = kit.Bold, FadeIn = 0.3, FadeOut = 0.3,
        };
        _project.TextClips.Add(t);
        return t;
    }

    private bool HasVideo(out string message)
    {
        message = L.T("Add a recording first – the brand elements are placed on its timeline.");
        return _project.VideoClips.Count > 0 && _project.OutputWidth > 0;
    }

    public string InsertIntro(BrandKit kit)
    {
        if (!HasVideo(out var msg)) return msg;
        const double dur = 4;
        double W = _project.OutputWidth, H = _project.OutputHeight;
        ShiftTimeline(dur);
        var clip = VideoClip.CreateBlack(dur);
        clip.Color = kit.PrimaryColor;
        _project.VideoClips.Insert(0, clip);
        string title = string.IsNullOrWhiteSpace(kit.IntroTitle)
            ? (_projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : L.T("My tutorial")) : kit.IntroTitle;
        bool logo = PngTools.LoadPicture(kit.LogoPath) != null;
        double titleY = logo ? H * 0.42 : H * 0.34;
        BrandText(kit, title, 0, dur, new Rect(W * 0.1, titleY, W * 0.8, H * 0.2), TextHAlign.Center, "#00000000");
        if (!string.IsNullOrWhiteSpace(kit.PresenterName))
            BrandText(kit, string.IsNullOrWhiteSpace(kit.PresenterRole) ? kit.PresenterName : $"{kit.PresenterName}  ·  {kit.PresenterRole}",
                0.4, dur - 0.4, new Rect(W * 0.2, titleY + H * 0.22, W * 0.6, H * 0.07), TextHAlign.Center, "#00000000");
        if (logo)
        {
            double s = Math.Min(W, H) * 0.22;
            var shape = new ShapeClip { Kind = ShapeKind.Image, ImagePath = kit.LogoPath, Start = 0, Duration = dur, FadeIn = 0.3, FadeOut = 0.3 };
            shape.SetPoints(W / 2 - s / 2, H * 0.12, W / 2 + s / 2, H * 0.12 + s);
            _project.ShapeClips.Add(shape);
        }
        SetSelection(clip);
        return L.T("Intro inserted – everything else moved back by 4 seconds.");
    }

    public string InsertOutro(BrandKit kit)
    {
        if (!HasVideo(out var msg)) return msg;
        const double dur = 4;
        double W = _project.OutputWidth, H = _project.OutputHeight;
        double start = TimelineMath.VideoDuration(TimelineMath.Layout(_project.VideoClips));
        var clip = VideoClip.CreateBlack(dur);
        clip.Color = kit.PrimaryColor;
        _project.VideoClips.Add(clip);
        BrandText(kit, string.IsNullOrWhiteSpace(kit.OutroTitle) ? L.T("Thanks for watching!") : kit.OutroTitle,
            start, dur, new Rect(W * 0.1, H * 0.34, W * 0.8, H * 0.2), TextHAlign.Center, "#00000000");
        if (!string.IsNullOrWhiteSpace(kit.Website))
            BrandText(kit, kit.Website, start + 0.4, dur - 0.4, new Rect(W * 0.2, H * 0.56, W * 0.6, H * 0.07), TextHAlign.Center, "#00000000");
        SetSelection(clip);
        return L.T("Outro added at the end of the video.");
    }

    public string InsertLowerThird(BrandKit kit)
    {
        if (!HasVideo(out var msg)) return msg;
        if (string.IsNullOrWhiteSpace(kit.PresenterName)) return L.T("Enter the presenter name first.");
        double W = _project.OutputWidth, H = _project.OutputHeight;
        string text = string.IsNullOrWhiteSpace(kit.PresenterRole) ? kit.PresenterName : kit.PresenterName + "\n" + kit.PresenterRole;
        var t = BrandText(kit, text, Timeline.Playhead, 5, new Rect(W * 0.04, H * 0.76, W * 0.34, H * 0.13), TextHAlign.Left, kit.PrimaryColor);
        t.Padding = Math.Round(H * 0.018);
        t.CornerRadius = Math.Round(H * 0.008);
        // accent line under the lower third
        var line = new ShapeClip { Kind = ShapeKind.Rectangle, IsFilled = true, FillColor = kit.AccentColor, StrokeThickness = 0, Shadow = false,
                                   Start = t.Start, Duration = t.Duration, FadeIn = 0.3, FadeOut = 0.3, CornerRadius = 0 };
        line.SetPoints(t.X, t.Y + t.Height + 2, t.X + t.Width * 0.35, t.Y + t.Height + 2 + Math.Max(3, H * 0.006));
        _project.ShapeClips.Add(line);
        SetSelection(t);
        return L.T("Lower third added at the playhead (5 s).");
    }

    public string AddWatermark(BrandKit kit)
    {
        if (!HasVideo(out var msg)) return msg;
        var pic = PngTools.LoadPicture(kit.LogoPath);
        if (pic == null) return L.T("Choose a logo file first.");
        double W = _project.OutputWidth, H = _project.OutputHeight;
        double w = W * 0.1, h = w * pic.PixelHeight / Math.Max(1, pic.PixelWidth), m = H * 0.03;
        double total = TimelineMath.OutputDuration(_project);
        var shape = new ShapeClip { Kind = ShapeKind.Image, ImagePath = kit.LogoPath, Opacity = 0.7, Start = 0, Duration = Math.Max(1, total), FadeIn = 0.5, FadeOut = 0.5 };
        shape.SetPoints(W - m - w, m, W - m, m + h);
        _project.ShapeClips.Add(shape);
        SetSelection(shape);
        return L.T("Logo watermark added for the whole video (top right).");
    }

    public string ApplyBrandToTexts(BrandKit kit)
    {
        foreach (var t in _project.TextClips)
        {
            t.FontFamily = kit.FontFamily;
            t.Bold = kit.Bold;
            t.Foreground = kit.TextColor;
        }
        var style = _project.LastTextStyle is { } last
            ? System.Text.Json.JsonSerializer.Deserialize<TextStyle>(System.Text.Json.JsonSerializer.Serialize(last))!
            : new TextStyle();
        style.FontFamily = kit.FontFamily;
        style.Bold = kit.Bold;
        style.Foreground = kit.TextColor;
        _project.LastTextStyle = style;
        return L.F("Brand font and text colour applied to {0} text box(es).", _project.TextClips.Count);
    }

    private void BrowseShapeImage_Click(object sender, RoutedEventArgs e)
    {
        if (PropertiesHost.Content is not ShapeClip shape) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = L.T("Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*"), Title = L.T("Choose image") };
        if (dlg.ShowDialog(this) != true) return;
        shape.ImagePath = dlg.FileName;
        RequestFrame();
    }

    private void CopyChapters_Click(object sender, RoutedEventArgs e)
    {
        if (_project.Markers.Count == 0) { StatusText.Text = L.T("There are no chapters yet – press C to add one at the playhead."); return; }
        var (text, warning) = ChapterMath.YouTube(_project, TimelineMath.OutputDuration(_project));
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { StatusText.Text = L.T("The clipboard is busy – please try again."); return; }
        StatusText.Text = L.T("Chapter list copied – paste it into the YouTube description.") + (warning != null ? "  ⚠ " + warning : "");
    }

    private async void AnalyseCameraBackground_Click(object sender, RoutedEventArgs e)
    {
        if (PropertiesHost.Content is not CameraClip clip || clip.Source is not { } source) return;
        if (!BackgroundMatting.IsModelInstalled &&
            MessageBox.Show(this,
                L.T("The background is separated with the neural network “Robust Video Matting” on this computer – nothing is uploaded.\n\n") +
                L.T("The model (about 15 MB) is downloaded once from GitHub. Continue?"),
                AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        var ct = ShowBusy(L.T("Preparing the AI background analysis …"));
        try
        {
            var progress = new Progress<(double Value, string Text)>(p => { BusyProgress.Value = p.Value; BusyText.Text = p.Text; });
            await BackgroundMatting.CreateMaskAsync(source, progress, ct);
            if (clip.Background == CameraBackground.Original) clip.Background = CameraBackground.Blur;
            _undo.Commit();
            _proxyKey = null; // same mask path, new content → render the preview again
            StatusText.Text = L.T("Background analysed – choose Blur, Color or Remove for each camera part.");
        }
        catch (OperationCanceledException) { StatusText.Text = L.T("Background analysis cancelled."); }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The background could not be analysed.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            HideBusy();
            PropertiesHost.Content = null;
            PropertiesHost.Content = clip;
            RequestFrame();
        }
    }

    public void AddZoomAt(double time)
    {
        if (_project.VideoClips.Count == 0) return;
        var (start, room) = FindFreeSlot(_project.ZoomClips.Select(z => (z.Start, z.End)), time, 0.8);
        if (room < 0.8) { StatusText.Text = L.T("There is no free space for a zoom here – zooms do not overlap."); return; }
        var zoom = new ZoomClip
        {
            Start = start, Duration = Math.Min(3, room), Scale = _project.AutoZoomScale,
            CenterX = _project.OutputWidth / 2.0, CenterY = _project.OutputHeight / 2.0,
        };
        _project.ZoomClips.Add(zoom);
        SetSelection(zoom);
        StatusText.Text = L.T("Zoom added – drag the bright window in the preview to the area you want to show, drag its corners for the strength.");
    }

    private void AutoZoom_Click(object sender, RoutedEventArgs e) => AutoZoom();

    public void AutoZoom()
    {
        if (!_project.Sources.Any(s => s.Clicks.Count > 0))
        {
            StatusText.Text = L.T("Auto zoom needs recorded mouse clicks – switch on 'Record clicks' in the recording options.");
            return;
        }
        // automatic zooms are replaced; zooms added or edited by hand stay
        foreach (var z in _project.ZoomClips.Where(z => z.IsAuto).ToList()) _project.ZoomClips.Remove(z);
        var manual = _project.ZoomClips.ToList();
        int added = 0;
        foreach (var z in ZoomMath.AutoZoom(_project, _project.AutoZoomScale))
        {
            if (manual.Any(m => m.Start < z.End && z.Start < m.End)) continue;
            _project.ZoomClips.Add(z);
            added++;
        }
        StatusText.Text = added == 0
            ? L.T("No zooms created – there are no clicks outside the existing zooms.")
            : L.F("{0} zoom(s) created from your clicks. Select one to adjust it; edited zooms are kept when you run Auto zoom again.", added);
    }

    public void AddMarkerAt(double time)
    {
        var marker = new ChapterMarker { Time = Math.Max(0, time), Title = L.F("Chapter {0}", _project.Markers.Count + 1) };
        _project.Markers.Add(marker);
        SetSelection(marker);
        RenameMarker(marker);
    }

    public void RenameMarker(ChapterMarker marker)
    {
        var title = TextPromptWindow.Ask(this, L.T("Chapter Title"), L.T("Title of the chapter (shown in the video player and in the YouTube chapter list):"), marker.Title);
        if (title != null) marker.Title = title;
    }

    private void ResyncVoice_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not VoiceClip vc) return;
        // the clip of the same recording that contains most of the voice
        var home = _project.VideoClips.Where(c => !c.IsBlack && c.SourceId == vc.SourceId)
            .Select(c => (Clip: c, Overlap: Math.Min(c.Out, vc.Out) - Math.Max(c.In, vc.In)))
            .Where(x => x.Overlap > 0.02).OrderByDescending(x => x.Overlap).Select(x => x.Clip).FirstOrDefault();
        if (home == null)
        {
            StatusText.Text = L.T("The part of the recording this voice belongs to is no longer on the video track.");
            return;
        }
        vc.VideoClipId = home.Id;
        vc.Offset = null;
        StatusText.Text = L.T("The voice is in sync with its picture again.");
    }

    public void InsertBlackClip(int index, double duration)
    {
        if (_project.OutputWidth <= 0 || _project.VideoClips.Count == 0)
        {
            StatusText.Text = L.T("Black clips can be added once the project contains a video.");
            return;
        }
        index = Math.Clamp(index, 0, _project.VideoClips.Count);
        duration = Math.Max(TimelineMath.MinClipLength, duration);
        // a black clip directly in front simply gets longer instead of adding a second one
        if (index > 0 && _project.VideoClips[index - 1] is { IsBlack: true } prevBlack)
        {
            prevBlack.EditableDuration = prevBlack.Duration + duration;
            SetSelection(prevBlack);
            StatusText.Text = L.F("Black clip extended to {0:0.0} s.", prevBlack.Duration);
            return;
        }
        var black = VideoClip.CreateBlack(duration);
        _project.VideoClips.Insert(index, black);
        SetSelection(black);
        StatusText.Text = L.F("Black clip of {0:0.0} s inserted – the voice track is silent here. Drag a voice clip onto it to add narration.", black.Duration);
    }

    public void SetTransition(VideoClip clip, TransitionKind kind)
    {
        clip.Transition = kind;
        if (kind != TransitionKind.None && clip.TransitionDuration < 0.1) clip.TransitionDuration = 0.8;
        SetSelection(clip);
        StatusText.Text = kind == TransitionKind.None ? L.T("Transition removed.") : L.F("Transition: {0}. Press Space to watch it.", TransitionCatalog.Get(kind).DisplayName);
    }

    public void DropFiles(string[] files, double time, TimelineTrack track)
    {
        var project = files.FirstOrDefault(f => f.EndsWith(AppInfo.ProjectExtension, StringComparison.OrdinalIgnoreCase));
        if (project != null) { OpenProject(project); return; }
        var audio = files.Where(TimelineControl.IsAudioFile).ToList();
        var video = files.Except(audio).ToList();
        if (video.Count > 0) _ = AddVideoFilesAsync(video);
        if (audio.Count > 0) _ = AddMusicFilesAsync(audio, track == TimelineTrack.Audio ? time : Timeline.Playhead);
    }

    // ---------------- button handlers ----------------

    private void Split_Click(object sender, RoutedEventArgs e) => SplitAtPlayhead();
    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();
    private void Duplicate_Click(object sender, RoutedEventArgs e) => DuplicateSelected();
    private void Undo_Click(object sender, RoutedEventArgs e) => _undo.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => _undo.Redo();

    private void TextPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TextClip t, Tag: string tag }) return;
        double W = _project.OutputWidth, H = _project.OutputHeight;
        (double x, double y, double w, double h) = tag switch
        {
            "lower" => (W * 0.1, H * 0.79, W * 0.8, H * 0.15),
            "center" => (W * 0.15, H * 0.35, W * 0.7, H * 0.3),
            "top" => (0, 0, W, H * 0.12),
            _ => (0, 0, W, H),
        };
        t.X = Math.Round(x); t.Y = Math.Round(y); t.Width = Math.Round(w); t.Height = Math.Round(h);
        t.Padding = Math.Round(Math.Min(w, h) * (tag == "full" ? 0.1 : 0.14));
        if (tag is "top" or "full") t.CornerRadius = 0;
    }

    /// <summary>Copies the sound / microphone volume of the selected clip to all video clips.</summary>
    /// <summary>
    /// Moves the microphone of an existing recording (part of the clip sound) onto the voice track:
    /// the stream is marked as separate and every clip of that recording gets its linked voice part.
    /// </summary>
    private void MoveMicToVoiceTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not VideoClip clip || _project.FindSource(clip.SourceId) is not { } src) return;
        int moved = 0;
        for (int k = 0; k < src.AudioStreams.Count; k++)
        {
            var stream = src.AudioStreams[k];
            if (!stream.IsMicrophone || stream.SeparateTrack) continue;
            stream.SeparateTrack = true;
            foreach (var c in _project.VideoClips.Where(x => x.SourceId == src.Id))
                _project.VoiceClips.Add(new VoiceClip
                {
                    VideoClipId = c.Id, SourceId = src.Id, StreamIndex = k,
                    In = 0, Out = Math.Round(src.Duration, 3), Volume = c.MicVolume, SourceName = src.DisplayName,
                });
            moved++;
        }
        if (moved == 0) return;
        _project.ResolveReferences();
        EnsureMediaCaches();
        // the properties panel shows HasMic → refresh it
        PropertiesHost.Content = null;
        PropertiesHost.Content = clip;
        StatusText.Text = L.T("The microphone of this recording is now on the voice track – it still follows every cut of the video.");
    }

    private void ApplyVolumeToAll_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not VideoClip v) return;
        foreach (var c in _project.VideoClips)
        {
            c.Volume = v.Volume;
            c.MicVolume = v.MicVolume;
        }
        StatusText.Text = L.T("Volumes applied to all video clips.");
    }

    private bool _autoLevelBusy;

    private async void AutoLevelMusic_Click(object sender, RoutedEventArgs e) => await AutoLevelMusicAsync();

    public void AutoLevelMusic() => _ = AutoLevelMusicAsync();

    /// <summary>
    /// Builds the music volume automation from the loudness of the voice track (see <see cref="AutoLevel"/>):
    /// music and voice end up at nearly the same loudness, with soft changes only where the voice stays louder or quieter.
    /// </summary>
    private async Task AutoLevelMusicAsync()
    {
        if (_autoLevelBusy) return;
        if (_project.VoiceClips.Count == 0)
        {
            StatusText.Text = L.T("Levelling needs a voice track – switch on 'Voice track' before recording or use 'Move mic to voice track'.");
            return;
        }
        if (_project.AudioClips.Count == 0) { StatusText.Text = L.T("Add music first – there is nothing to level yet."); return; }
        if (!EnsureFfmpeg()) return;

        _autoLevelBusy = true;
        AutoLevelButton.IsEnabled = false;
        PausePlayback();
        StatusText.Text = L.T("Measuring the loudness of voice and music…");
        try
        {
            // analysed on a copy in the background: the editor stays responsive and edits meanwhile cannot interfere
            var snapshot = Project.FromJson(_project.ToJson());
            var points = await Task.Run(() => AutoLevel.AnalyseAsync(snapshot, new AutoLevelSettings()));
            if (points.Count == 0)
            {
                StatusText.Text = L.T("Voice and music never play at the same time – the volume automation was not changed.");
                return;
            }
            // one undo step: clear + add happen together (the undo manager coalesces the burst)
            _project.MusicAutomation.Clear();
            foreach (var (time, level) in points) _project.MusicAutomation.Add(new VolumePoint { Time = time, Level = level });
            int changes = Math.Max(0, (points.Count - 1) / 2);
            StatusText.Text = changes == 0
                ? L.F("Music levelled to the voice: constant {0:0} % – the voice keeps an even loudness.", points[0].Level * 100)
                : L.F("Music levelled to the voice: start at {0:0} %, {1} soft change(s) where the voice gets louder or quieter. Undo with Ctrl+Z.", points[0].Level * 100, changes);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("Levelling failed: ") + ex.Message;
        }
        finally
        {
            _autoLevelBusy = false;
            UpdateCommandStates();
        }
    }

    private void ClearMusicAutomation_Click(object sender, RoutedEventArgs e)
    {
        if (_project.MusicAutomation.Count == 0) return;
        _project.MusicAutomation.Clear();
        StatusText.Text = L.T("Music volume automation cleared.");
    }

    private void FitMusic_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not AudioClip a) return;
        double videoEnd = TimelineMath.OutputDuration(_project);
        if (videoEnd <= 0) return;
        a.Start = 0;
        a.Duration = Math.Max(TimelineMath.MinClipLength, Math.Min(a.SourceDuration - a.In, videoEnd));
    }

    private void FocusTextEditor()
    {
        _focusTextEditor = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (FindChild<TextBox>(PropertiesHost, "TextEditor") is { } tb) TextEditor_Loaded(tb, new RoutedEventArgs());
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void TextEditor_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_focusTextEditor || sender is not TextBox tb) return;
        _focusTextEditor = false;
        tb.Focus();
        tb.SelectAll();
    }

    private static T? FindChild<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t && t.Name == name) return t;
            if (FindChild<T>(child, name) is { } found) return found;
        }
        return null;
    }

    // ---------------- transport ----------------

    private double FrameDuration => 1.0 / Math.Max(1, _project.Fps);

    private void Step(double seconds)
    {
        PausePlayback();
        double end = TimelineMath.ContentEnd(_project);
        Timeline.Playhead = Math.Clamp(Math.Round((Timeline.Playhead + seconds) / FrameDuration) * FrameDuration, 0, end);
        Timeline.EnsureVisible(Timeline.Playhead);
    }

    private void GoStart_Click(object sender, RoutedEventArgs e) { PausePlayback(); Timeline.Playhead = 0; Timeline.EnsureVisible(0); }
    // ---------------- frame snapshot ----------------

    private bool _snapshotBusy;

    /// <summary>Renders the finished frame at the playhead in the original video size (null on error).</summary>
    private async Task<System.Windows.Media.Imaging.BitmapSource?> RenderSnapshotAsync()
    {
        if (_project.VideoClips.Count == 0)
        {
            MessageBox.Show(this, L.T("There is no video yet – record or import a video first."), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        if (_snapshotBusy || !EnsureFfmpeg()) return null;
        _snapshotBusy = true;
        PausePlayback();
        _undo.Commit();
        var oldCursor = Cursor;
        Cursor = Cursors.Wait;
        try
        {
            return await FrameSnapshot.RenderAsync(_project, Timeline.Playhead, _grabber);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The frame could not be rendered.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            Cursor = oldCursor;
            _snapshotBusy = false;
        }
    }

    private async void SaveFrame_Click(object sender, RoutedEventArgs e)
    {
        double at = Timeline.Playhead;
        var image = await RenderSnapshotAsync();
        if (image == null) return;

        var settings = AppSettings.Current;
        var folder = settings.LastSnapshotFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var baseName = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : "AF.DVR";
        var stamp = TimeSpan.FromSeconds(at).ToString(@"m\-ss\.ff", System.Globalization.CultureInfo.InvariantCulture);
        var dlg = new SaveFileDialog
        {
            Title = L.T("Save frame as PNG"),
            Filter = L.T("PNG image (*.png)|*.png"),
            InitialDirectory = folder,
            FileName = $"{baseName} {stamp}.png",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            FrameSnapshot.SavePng(image, dlg.FileName);
            settings.LastSnapshotFolder = Path.GetDirectoryName(dlg.FileName);
            settings.Save();
            StatusText.Text = L.F("Frame saved: {0} ({1} × {2})", Path.GetFileName(dlg.FileName), image.PixelWidth, image.PixelHeight);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The image could not be saved.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CopyFrameAsync()
    {
        var image = await RenderSnapshotAsync();
        if (image == null) return;
        try
        {
            Clipboard.SetImage(image);
            StatusText.Text = L.F("Frame copied to the clipboard ({0} × {1}).", image.PixelWidth, image.PixelHeight);
        }
        catch (Exception ex)
        {
            StatusText.Text = L.T("The clipboard is busy – please try again. ") + ex.Message;
        }
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    private void GoEnd_Click(object sender, RoutedEventArgs e) { PausePlayback(); Timeline.Playhead = TimelineMath.OutputDuration(_project); Timeline.EnsureVisible(Timeline.Playhead); }
    private void PrevFrame_Click(object sender, RoutedEventArgs e) => Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : -FrameDuration);
    private void NextFrame_Click(object sender, RoutedEventArgs e) => Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : FrameDuration);

    // ---------------- zoom ----------------

    private static double SliderToPps(double v) => TimelineControl.MinPps * Math.Pow(TimelineControl.MaxPps / TimelineControl.MinPps, v);
    private static double PpsToSlider(double pps) => Math.Log(pps / TimelineControl.MinPps) / Math.Log(TimelineControl.MaxPps / TimelineControl.MinPps);

    private void SyncZoomSlider()
    {
        _syncingZoom = true;
        ZoomSlider.Value = Math.Clamp(PpsToSlider(Timeline.PixelsPerSecond), 0, 1);
        _syncingZoom = false;
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingZoom || Timeline == null) return;
        Timeline.PixelsPerSecond = SliderToPps(e.NewValue);
        Timeline.EnsureVisible(Timeline.Playhead);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.PixelsPerSecond = Math.Min(TimelineControl.MaxPps, Timeline.PixelsPerSecond * 1.5);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.PixelsPerSecond = Math.Max(TimelineControl.MinPps, Timeline.PixelsPerSecond / 1.5);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => Timeline.ZoomToFit();

    // =====================================================================
    //  Files: new / open / save / export
    // =====================================================================

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges()) return;
        LoadProject(new Project(), null);
        StatusText.Text = L.T("New project.");
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = ProjectFilter, Title = L.T("Open project") };
        if (dlg.ShowDialog(this) == true) OpenProject(dlg.FileName);
    }

    private void OpenProject(string path)
    {
        if (!ConfirmDiscardChanges()) return;
        try
        {
            var p = Project.FromJson(File.ReadAllText(path));
            var missing = p.Sources.Where(s => !File.Exists(s.Path)).Select(s => s.Path).ToList();
            LoadProject(p, path);
            AppSettings.Current.AddRecentProject(path);
            RefreshRecentProjects();
            if (missing.Count > 0)
                MessageBox.Show(this, L.T("These media files are missing and will not be shown or rendered:\n\n") + string.Join("\n", missing),
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = L.F("Opened {0}.", Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The project could not be opened.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---------------- recent projects (start screen) ----------------

    private const int RecentProjectsShown = 3;

    /// <summary>Rebuilds the buttons of the (up to three) most recently used projects that still exist.</summary>
    private void RefreshRecentProjects()
    {
        RecentList.Children.Clear();
        var recent = AppSettings.Current.RecentProjects.Where(File.Exists).Take(RecentProjectsShown).ToList();
        RecentPanel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var path in recent)
            RecentList.Children.Add(CreateRecentButton(path));
    }

    private Button CreateRecentButton(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var folder = Path.GetDirectoryName(path) ?? "";
        DateTime saved = File.GetLastWriteTime(path);
        string when = saved.Date == DateTime.Today ? L.F("today {0:HH:mm}", saved)
                    : saved.Date == DateTime.Today.AddDays(-1) ? L.F("yesterday {0:HH:mm}", saved)
                    : saved.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 12, 0),
            Background = (Brush)FindResource("AccentSoftBrush"),
            Child = new TextBlock { Text = "\uE8A5", Style = (Style)FindResource("Icon"), Foreground = (Brush)FindResource("AccentLightBrush") },
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = folder, FontSize = 11.5, Foreground = (Brush)FindResource("TextDimBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        var date = new TextBlock { Text = when, FontSize = 11.5, Foreground = (Brush)FindResource("TextDimBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(date, 2);
        grid.Children.Add(icon);
        grid.Children.Add(texts);
        grid.Children.Add(date);

        var button = new Button
        {
            Content = grid,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 14, 8),
            Margin = new Thickness(0, 0, 0, 6),
            MinWidth = 420,
            Tag = path,
        };
        Super.SetCaption(button, L.T("Open ") + name);
        Super.SetDescription(button, L.T("Opens this recently used project and continues editing where you left off.\n") + path);
        Super.SetTip(button, L.T("Right-click to remove the project from this list (the file itself is not deleted)."));
        button.Click += (_, _) =>
        {
            if (File.Exists(path)) OpenProject(path);
            else
            {
                MessageBox.Show(this, L.T("The project file no longer exists:\n") + path, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                AppSettings.Current.RemoveRecentProject(path);
                RefreshRecentProjects();
            }
        };

        var remove = new MenuItem { Header = L.T("Remove from list"), Icon = new TextBlock { Text = "\uE711", Style = (Style)FindResource("Icon"), FontSize = 12 } };
        remove.Click += (_, _) => { AppSettings.Current.RemoveRecentProject(path); RefreshRecentProjects(); };
        var showFolder = new MenuItem { Header = L.T("Show in Explorer"), Icon = new TextBlock { Text = "\uE8B7", Style = (Style)FindResource("Icon"), FontSize = 12 } };
        showFolder.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { /* ignore */ }
        };
        button.ContextMenu = new ContextMenu { Items = { showFolder, remove } };
        return button;
    }

    // ---------------- working folder (recording options) ----------------

    private void UpdateWorkFolderDisplay()
    {
        var current = AppSettings.WorkFolderPath;
        bool isDefault = string.IsNullOrWhiteSpace(AppSettings.Current.WorkFolder);
        WorkFolderText.Text = current;
        WorkFolderText.ToolTip = current;
        var free = AppSettings.FreeSpaceText(current);
        WorkFolderInfo.Text = (isDefault ? L.T("Default folder") : L.T("Custom folder")) + (free.Length > 0 ? " · " + free : "")
                              + L.T(" · recordings, previews, caches");
        ResetWorkFolderButton.IsEnabled = !isDefault;
    }

    private void ChooseWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = L.T("Choose the working folder for recordings, previews and caches"),
            InitialDirectory = AppSettings.WorkFolderPath,
        };
        bool ok = dlg.ShowDialog(this) == true;
        RecordSettingsPopup.IsOpen = true; // the modal dialog closes the popup – show it again
        if (!ok) return;

        if (!AppSettings.IsWritable(dlg.FolderName, out var error))
        {
            MessageBox.Show(this, L.T("Files cannot be created in this folder:\n") + error, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AppSettings.Current.WorkFolder = dlg.FolderName;
        AppSettings.Current.Save();
        UpdateWorkFolderDisplay();
        StatusText.Text = L.F("New recordings are now stored in {0}.", AppSettings.RecordingsFolder);
    }

    private void OpenWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"\"{AppSettings.WorkFolderPath}\""); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name); }
    }

    private void ResetWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.WorkFolder = null;
        AppSettings.Current.Save();
        UpdateWorkFolderDisplay();
        StatusText.Text = L.F("New recordings are stored in the default folder again ({0}).", AppSettings.RecordingsFolder);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveProject(saveAs: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));

    private bool SaveProject(bool saveAs)
    {
        var path = _projectPath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog { Filter = ProjectFilter, FileName = L.T("My recording") + AppInfo.ProjectExtension, Title = L.T("Save project") };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            var json = _undo.CurrentJson;
            File.WriteAllText(path, json, new UTF8Encoding(false));
            _projectPath = path;
            _dirty = false;
            _autosavedJson = null;
            Recovery.DeleteAutosave();
            UpdateTitle();
            AppSettings.Current.AddRecentProject(path);
            RefreshRecentProjects();
            StatusText.Text = L.F("Saved {0}.", Path.GetFileName(path));
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The project could not be saved.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // =====================================================================
    //  Autosave and crash recovery
    // =====================================================================

    private readonly System.Windows.Threading.DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(Recovery.AutosaveSeconds) };
    private string? _autosavedJson;

    private void AutosaveNow()
    {
        if (!IsDirty) return;
        string json;
        try { json = _undo.CurrentJson; } catch (InvalidOperationException) { return; }
        if (json == _autosavedJson) return;
        _autosavedJson = json;
        Recovery.WriteAutosave(json, _projectPath);
    }

    private async Task OfferRecoveryAsync()
    {
        // 1) unsaved project changes (first, so a repaired recording is added to the restored project)
        if (Recovery.FindAutosave() is { } auto)
        {
            string name = auto.Info.ProjectPath != null ? Path.GetFileName(auto.Info.ProjectPath) : L.T("an unsaved project");
            var r = MessageBox.Show(this,
                L.F("AF.DVR was not closed properly. Restore the automatically saved state of {0} from {1:g}?", name, auto.Info.SavedAt),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes)
            {
                try
                {
                    var p = Project.FromJson(auto.Json);
                    LoadProject(p, auto.Info.ProjectPath);
                    _dirty = true;
                    UpdateTitle();
                    StatusText.Text = L.T("Project restored – save it to keep the changes.");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, L.T("The automatically saved project could not be restored.\n\n") + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            else Recovery.DeleteAutosave();
        }

        // 2) a recording that was cut off by a crash or power failure
        var interrupted = Recovery.FindInterruptedRecordings();
        if (interrupted.Count > 0 && Ffmpeg.IsAvailable)
        {
            var r = MessageBox.Show(this,
                L.F("AF.DVR was closed during a recording. {0} recorded part(s) were found:\n\n", interrupted.Count) +
                string.Join("\n", interrupted.Select(i => "• " + Path.GetFileName(i.Path))) +
                L.T("\n\nRepair them and add them to the timeline?\n(No = keep the files in the recordings folder, Cancel = ask again next time)"),
                AppInfo.Name, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Yes)
            {
                ShowBusy(L.T("Repairing the interrupted recording …"), cancellable: false);
                var files = new List<(string, IReadOnlyList<AudioStreamInfo>?, RecordedCamera?)>();
                try
                {
                    foreach (var entry in interrupted)
                    {
                        string video = await Recovery.RepairAsync(entry.Path);
                        RecordedCamera? camera = null;
                        if (entry.CameraPath != null && File.Exists(entry.CameraPath) && new FileInfo(entry.CameraPath).Length > 4096)
                            camera = new RecordedCamera(await Recovery.RepairAsync(entry.CameraPath), entry.CameraDevice ?? "Camera", entry.CameraOffset);
                        files.Add((video, entry.AudioStreams.Count > 0 ? entry.AudioStreams : null, camera));
                    }
                }
                finally { HideBusy(); }
                await AddVideoFilesAsync(files);
                Recovery.ClearJournal();
                StatusText.Text = L.T("Interrupted recording restored – check the lip sync of the camera if the end looks off.");
            }
            else if (r == MessageBoxResult.No) Recovery.ClearJournal();
        }
    }

    private bool ConfirmDiscardChanges()
    {
        if (!IsDirty) return true;
        var r = MessageBox.Show(this, L.T("Do you want to save the changes to the current project?"), AppInfo.Name,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r switch
        {
            MessageBoxResult.Yes => SaveProject(false),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_project.VideoClips.Count == 0)
        {
            MessageBox.Show(this, L.T("There is nothing to export yet – record or import a video first."), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!EnsureFfmpeg()) return;
        PausePlayback();
        _undo.Commit();
        var name = _projectPath != null ? Path.GetFileNameWithoutExtension(_projectPath) : $"AF.DVR {DateTime.Now:yyyy-MM-dd HH-mm}";
        new ExportWindow(_project, name) { Owner = this }.ShowDialog();
    }

    // =====================================================================
    //  FFmpeg availability
    // =====================================================================

    private void UpdateFfmpegStatus()
    {
        if (Ffmpeg.IsAvailable)
        {
            FfmpegStatus.Text = "FFmpeg: " + Ffmpeg.Path;
            FfmpegWarning.Visibility = Visibility.Collapsed;
        }
        else
        {
            FfmpegStatus.Text = L.T("FFmpeg not found");
            FfmpegWarning.Text = L.T("FFmpeg was not found. Put ffmpeg.exe next to ") + AppInfo.ExeName + L.T(" (or in a subfolder \"ffmpeg\"), ") +
                                 L.T("or install it with:  winget install Gyan.FFmpeg");
            FfmpegWarning.Visibility = Visibility.Visible;
        }
    }

    private bool EnsureFfmpeg()
    {
        if (Ffmpeg.IsAvailable) return true;
        Ffmpeg.Reset();
        if (Ffmpeg.IsAvailable) { UpdateFfmpegStatus(); return true; }

        var r = MessageBox.Show(this,
            AppInfo.Name + L.T(" uses FFmpeg for recording and rendering, but ffmpeg.exe was not found.\n\n") +
            L.T("Install it with \"winget install Gyan.FFmpeg\" or download it from ffmpeg.org.\n\n") +
            L.T("Do you want to locate ffmpeg.exe now?"), L.T("FFmpeg required"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return false;
        var dlg = new OpenFileDialog { Filter = "ffmpeg.exe|ffmpeg.exe|Programs|*.exe", Title = L.T("Locate ffmpeg.exe") };
        if (dlg.ShowDialog(this) != true) return false;
        Ffmpeg.Reset(dlg.FileName);
        AppSettings.Current.FfmpegPath = dlg.FileName;
        AppSettings.Current.Save();
        UpdateFfmpegStatus();
        return Ffmpeg.IsAvailable;
    }

    // =====================================================================
    //  Keyboard
    // =====================================================================

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool typing = Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem;

        if (ctrl)
        {
            switch (key)
            {
                case Key.S: SaveProject(shift); e.Handled = true; return;
                case Key.E: Export_Click(this, e); e.Handled = true; return;
                case Key.C when shift: e.Handled = true; await CopyFrameAsync(); return;
                case Key.O: Open_Click(this, e); e.Handled = true; return;
                case Key.N: NewProject_Click(this, e); e.Handled = true; return;
                case Key.R: e.Handled = true; await RecordAsync(); return;
            }
            if (typing) return; // let text boxes handle Ctrl+Z, Ctrl+C …
            switch (key)
            {
                case Key.Z when shift: _undo.Redo(); e.Handled = true; return;
                case Key.Z: _undo.Undo(); e.Handled = true; return;
                case Key.Y: _undo.Redo(); e.Handled = true; return;
                case Key.D: DuplicateSelected(); e.Handled = true; return;
                case Key.D0 or Key.NumPad0: Timeline.ZoomToFit(); e.Handled = true; return;
                case Key.OemPlus or Key.Add: ZoomIn_Click(this, e); e.Handled = true; return;
                case Key.OemMinus or Key.Subtract: ZoomOut_Click(this, e); e.Handled = true; return;
            }
            return;
        }

        if (typing) return;
        // arrow keys nudge the selected text box / shape when the preview has focus
        if (Preview.IsKeyboardFocused && _selected is TextClip or ShapeClip or CameraClip && key is Key.Left or Key.Right or Key.Up or Key.Down) return;

        // Alt+1 … Alt+0: draw a shape (see the shape menu: 1–7 figures, 8 blur, 9 pixelate, 0 image)
        if (Keyboard.Modifiers == ModifierKeys.Alt && key >= Key.D0 && key <= Key.D9)
        {
            int index = key == Key.D0 ? 9 : key - Key.D1;
            if (index < ShapeCatalog.All.Count) AddShapeAt(Timeline.Playhead, ShapeCatalog.All[index].Kind);
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.Space: e.Handled = true; await TogglePlaybackAsync(); break;
            case Key.S: SplitAtPlayhead(); e.Handled = true; break;
            case Key.C: AddMarkerAt(Timeline.Playhead); e.Handled = true; break;
            case Key.Z: AddZoomAt(Timeline.Playhead); e.Handled = true; break;
            case Key.H when _selected is CameraClip hc:
                hc.Hidden = !hc.Hidden;
                StatusText.Text = hc.Hidden ? L.T("Camera hidden in this part.") : L.T("Camera shown in this part.");
                e.Handled = true;
                break;
            case Key.Delete or Key.Back: DeleteSelected(); e.Handled = true; break;
            case Key.T: AddTextAt(Timeline.Playhead); e.Handled = true; break;
            case Key.G: ShapeMenu_Click(ShapeButton, e); e.Handled = true; break;
            case Key.M: AddMusicAt(Timeline.Playhead); e.Handled = true; break;
            case Key.P: SaveFrame_Click(SnapshotButton, e); e.Handled = true; break;
            case Key.F1: About_Click(this, e); e.Handled = true; break;
            case Key.Home: GoStart_Click(this, e); e.Handled = true; break;
            case Key.End: GoEnd_Click(this, e); e.Handled = true; break;
            case Key.Left: Step(shift ? -1 : -FrameDuration); e.Handled = true; break;
            case Key.Right: Step(shift ? 1 : FrameDuration); e.Handled = true; break;
            case Key.Escape:
                if (Preview.DrawKind != null) Preview.CancelDraw(); else SetSelection(null);
                e.Handled = true;
                break;
        }
    }

    // =====================================================================
    //  Closing
    // =====================================================================

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscardChanges()) { e.Cancel = true; return; }
        _autosaveTimer.Stop();
        Recovery.DeleteAutosave(); // closed properly – nothing to restore next time
        PausePlayback();
        _voiceWindow?.Close();
        _liveVoice.Dispose();
        Player.Close();
        DeleteProxy();
        try
        {
            foreach (var f in Directory.GetFiles(AppSettings.TempFolder, "preview_*.mp4")) File.Delete(f);
            foreach (var f in Directory.GetFiles(AppSettings.TempFolder, "livevoice_*.txt")) File.Delete(f);
        }
        catch { /* files still in use */ }
    }
}
