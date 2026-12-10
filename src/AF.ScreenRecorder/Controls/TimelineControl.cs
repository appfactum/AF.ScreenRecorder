using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Controls;

/// <summary>Callbacks from the timeline into the editor.</summary>
public interface ITimelineHost
{
    void SplitAtPlayhead();
    void DeleteSelected();
    void DuplicateSelected();
    void AddTextAt(double time);
    /// <summary>Starts drawing a new shape of this kind in the preview, shown from <paramref name="time"/>.</summary>
    void AddShapeAt(double time, ShapeKind kind);
    void AddMusicAt(double time);
    void SetTransition(VideoClip clip, TransitionKind kind);
    /// <summary>Inserts a black clip of this length before the video clip at <paramref name="index"/> (Count = at the end).</summary>
    void InsertBlackClip(int index, double duration);
    /// <summary>Creates the music volume automation from the loudness of the voice track.</summary>
    void AutoLevelMusic();
    /// <summary>Gives every camera clip the position, size and look of this one.</summary>
    void ApplyCameraToAll(CameraClip source);
    /// <summary>Adds a zoom at this time (centred on the video).</summary>
    void AddZoomAt(double time);
    /// <summary>Creates zooms from the recorded clicks.</summary>
    void AutoZoom();
    /// <summary>Adds a chapter marker at this time.</summary>
    void AddMarkerAt(double time);
    void RenameMarker(ChapterMarker marker);
    void DropFiles(string[] files, double time, TimelineTrack track);
}

public enum TimelineTrack { None, Ruler, Video, Camera, Zoom, Text, Shape, Voice, Audio }

/// <summary>
/// Custom-drawn multi-track timeline: ruler, sequential video track (with filmstrip and transitions),
/// text box track and music track (with waveform). Supports trimming, moving, reordering and snapping.
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
    // ---------------- geometry ----------------
    public const double X0 = 16;
    public const double RulerHeight = 28;
    public const double VideoTop = 36, VideoHeight = 84;
    public const double CameraTop = 128, CameraHeight = 40;
    public const double ZoomTop = 176, ZoomHeight = 34;
    public const double TextTop = 218, TextHeight = 46;
    public const double ShapeTop = 272, MinShapeHeight = 46;
    public const double VoiceHeight = 50;
    public const double AudioHeight = 58;
    private const double TrackGap = 8;
    /// <summary>Height of everything except the shape track (ruler, other tracks, gaps, bottom margin).</summary>
    private const double FixedHeight = ShapeTop + TrackGap + VoiceHeight + TrackGap + AudioHeight + TrackGap;

    // The shape track grows with the timeline area, so overlapping shapes get taller rows.
    public double ShapeHeight => ShapeTrackHeight;
    public double VoiceTop => ShapeTop + ShapeHeight + TrackGap;
    public double AudioTop => VoiceTop + VoiceHeight + TrackGap;
    public double TotalHeight => AudioTop + AudioHeight + TrackGap;

    public static readonly DependencyProperty ShapeTrackHeightProperty = DependencyProperty.Register(nameof(ShapeTrackHeight), typeof(double),
        typeof(TimelineControl), new FrameworkPropertyMetadata(MinShapeHeight, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Current height of the shape track (the track header in the window binds to it).</summary>
    public double ShapeTrackHeight { get => (double)GetValue(ShapeTrackHeightProperty); private set => SetValue(ShapeTrackHeightProperty, value); }
    private const double EdgeZone = 7;
    private const double SnapPixels = 9;

    // ---------------- brushes ----------------
    private static readonly Brush TrackBg = F(new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)));
    private static readonly Brush RulerBg = F(new SolidColorBrush(Color.FromRgb(0x1D, 0x21, 0x29)));
    private static readonly Brush TickBrush = F(new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x72)));
    private static readonly Brush LabelBrush = F(new SolidColorBrush(Color.FromRgb(0x98, 0xA0, 0xAE)));
    private static readonly Brush HintBrush = F(new SolidColorBrush(Color.FromRgb(0x5E, 0x66, 0x75)));
    private static readonly Brush VideoFill = F(new SolidColorBrush(Color.FromRgb(0x24, 0x34, 0x55)));
    private static readonly Brush VideoHeader = F(new SolidColorBrush(Color.FromArgb(200, 0x14, 0x1C, 0x2E)));
    private static readonly Pen VideoPen = P(new Pen(new SolidColorBrush(Color.FromArgb(160, 0x4F, 0x8C, 0xFF)), 1));
    private static readonly Brush TextFill = F(new SolidColorBrush(Color.FromRgb(0x4A, 0x37, 0x17)));
    private static readonly Brush ShapeFill = F(new SolidColorBrush(Color.FromRgb(0x33, 0x23, 0x55)));
    private static readonly Pen ShapePen = P(new Pen(new SolidColorBrush(Color.FromArgb(200, 0x9B, 0x6B, 0xFF)), 1));
    private static readonly Pen TextPen = P(new Pen(new SolidColorBrush(Color.FromArgb(200, 0xF2, 0xA9, 0x3B)), 1));
    private static readonly Brush AudioFill = F(new SolidColorBrush(Color.FromRgb(0x15, 0x45, 0x3C)));
    private static readonly Brush WaveBrush = F(new SolidColorBrush(Color.FromArgb(220, 0x2F, 0xBF, 0x9F)));
    private static readonly Pen ClickDotPen = P(new Pen(Brushes.White, 1));
    private static readonly Brush ClipWaveBg = F(new SolidColorBrush(Color.FromArgb(170, 0x0C, 0x14, 0x1C)));
    private static readonly Brush DimText = F(new SolidColorBrush(Color.FromRgb(0xB4, 0xBA, 0xC6)));
    private static readonly Brush BlackClipFill = F(new SolidColorBrush(Color.FromRgb(0x07, 0x08, 0x0B)));
    private static readonly Brush BlackClipHeader = F(new SolidColorBrush(Color.FromRgb(0x1D, 0x20, 0x27)));
    private static readonly Brush GapFill = F(new LinearGradientBrush(
        new GradientStopCollection { new GradientStop(Color.FromArgb(150, 0, 0, 0), 0), new GradientStop(Color.FromArgb(150, 0, 0, 0), 0.5),
                                     new GradientStop(Color.FromArgb(150, 0x30, 0x34, 0x3C), 0.5), new GradientStop(Color.FromArgb(150, 0x30, 0x34, 0x3C), 1) },
        new Point(0, 0), new Point(8, 8)) { MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat });
    private static readonly Pen GapPen = P(new Pen(new SolidColorBrush(Color.FromArgb(220, 0xE7, 0xE9, 0xEE)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Brush ZoomFill = F(new SolidColorBrush(Color.FromRgb(0x4A, 0x3A, 0x12)));
    private static readonly Pen ZoomPen = P(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x3B)), 1));
    private static readonly Brush ZoomRamp = F(new SolidColorBrush(Color.FromArgb(110, 0xFF, 0xC1, 0x3B)));
    private static readonly Brush MarkerBrush = F(new SolidColorBrush(Color.FromRgb(0x3B, 0xD1, 0x8F)));
    private static readonly Brush CameraFill = F(new SolidColorBrush(Color.FromRgb(0x10, 0x34, 0x33)));
    private static readonly Pen CameraPen = P(new Pen(new SolidColorBrush(Color.FromArgb(210, 0x2E, 0xC4, 0xB6)), 1));
    private static readonly Brush CameraHiddenHatch = F(new LinearGradientBrush(
        new GradientStopCollection { new GradientStop(Color.FromArgb(200, 0x12, 0x15, 0x1A), 0), new GradientStop(Color.FromArgb(200, 0x12, 0x15, 0x1A), 0.5),
                                     new GradientStop(Color.FromArgb(120, 0x2E, 0xC4, 0xB6), 0.5), new GradientStop(Color.FromArgb(120, 0x2E, 0xC4, 0xB6), 0.56),
                                     new GradientStop(Color.FromArgb(200, 0x12, 0x15, 0x1A), 0.56), new GradientStop(Color.FromArgb(200, 0x12, 0x15, 0x1A), 1) },
        new Point(0, 0), new Point(10, 10)) { MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat });
    private static readonly Brush MutedVeil = F(new SolidColorBrush(Color.FromArgb(170, 0x10, 0x12, 0x16)));
    private static readonly Brush VoiceOverhang = F(new SolidColorBrush(Color.FromArgb(60, 0xFF, 0x6B, 0x9B)));
    private static readonly Brush VoiceFill = F(new SolidColorBrush(Color.FromRgb(0x4A, 0x1C, 0x30)));
    private static readonly Brush VoiceWave = F(new SolidColorBrush(Color.FromArgb(230, 0xFF, 0x6B, 0x9B)));
    private static readonly Pen VoicePen = P(new Pen(new SolidColorBrush(Color.FromArgb(210, 0xFF, 0x6B, 0x9B)), 1));
    private static readonly Pen VoiceLinkPen = P(new Pen(new SolidColorBrush(Color.FromArgb(70, 0xFF, 0x6B, 0x9B)), 1) { DashStyle = DashStyles.Dot });
    private static readonly Pen AudioPen =P(new Pen(new SolidColorBrush(Color.FromArgb(200, 0x2F, 0xBF, 0x9F)), 1));
    private static readonly Pen EnvelopePen = P(new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1.2));
    private static readonly Pen SelectedPen = P(new Pen(Brushes.White, 2));
    private static readonly Brush PlayheadBrush = F(new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x5E)));
    private static readonly Pen PlayheadPen = P(new Pen(PlayheadBrush, 1.5));
    private static readonly Pen SnapPen = P(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD8, 0x4D)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen InsertPen = P(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD8, 0x4D)), 3));
    private static readonly Brush TransitionFill = F(new LinearGradientBrush(Color.FromArgb(150, 0x9B, 0x6B, 0xFF), Color.FromArgb(150, 0x4F, 0x8C, 0xFF), 0));
    private static readonly Brush MarkerFill = F(new SolidColorBrush(Color.FromRgb(0x2D, 0x32, 0x3E)));
    private static readonly Brush MarkerActiveFill = F(new SolidColorBrush(Color.FromRgb(0x7A, 0x5C, 0xFF)));
    private static readonly Pen MarkerPen = P(new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xCE, 0xDA)), 1));
    private static readonly Typeface UiFace = new("Segoe UI");
    private static readonly Typeface UiBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface IconFace = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static Brush F(Brush b) { b.Freeze(); return b; }
    private static Pen P(Pen p) { p.Freeze(); return p; }

    // ---------------- dependency properties ----------------
    public static readonly DependencyProperty ProjectProperty = DependencyProperty.Register(nameof(Project), typeof(Project), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(nameof(PixelsPerSecond), typeof(double), typeof(TimelineControl),
        new FrameworkPropertyMetadata(60.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault),
        v => (double)v > 0);

    public static readonly DependencyProperty PlayheadProperty = DependencyProperty.Register(nameof(Playhead), typeof(double), typeof(TimelineControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(TimelineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((TimelineControl)d).SelectionChanged?.Invoke(d, EventArgs.Empty)));

    public Project? Project { get => (Project?)GetValue(ProjectProperty); set => SetValue(ProjectProperty, value); }
    public double PixelsPerSecond { get => (double)GetValue(PixelsPerSecondProperty); set => SetValue(PixelsPerSecondProperty, value); }
    public double Playhead { get => (double)GetValue(PlayheadProperty); set => SetValue(PlayheadProperty, value); }
    public object? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }

    public event EventHandler? SelectionChanged;
    /// <summary>Raised when the user scrubs (so the editor can pause playback).</summary>
    public event EventHandler? UserSeeked;

    public ITimelineHost? Host { get; set; }
    public Func<string, Filmstrip?>? FilmstripProvider { get; set; }
    public Func<string, Waveform?>? WaveformProvider { get; set; }

    public const double MinPps = 4, MaxPps = 600;

    private ScrollViewer? _scroll;
    private List<VideoClipLayout> _layout = new();

    public TimelineControl()
    {
        Focusable = true;
        AllowDrop = true;
        ClipToBounds = true;
        Loaded += (_, _) =>
        {
            _scroll = FindAncestor<ScrollViewer>(this);
            if (_scroll != null) _scroll.SizeChanged += (_, _) => InvalidateMeasure();
            // the vertical scroll viewer around all tracks = the height the timeline area currently has
            _outer = _scroll != null ? FindAncestor<ScrollViewer>(_scroll) : null;
            if (_outer != null)
            {
                _outer.SizeChanged += (_, _) => UpdateShapeTrackHeight();
                UpdateShapeTrackHeight();
            }
        };
    }

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        var p = VisualTreeHelper.GetParent(d);
        while (p != null && p is not T) p = VisualTreeHelper.GetParent(p);
        return p as T;
    }

    private ScrollViewer? _outer;

    /// <summary>Gives the shape track all the height the other tracks don't need (but at least its minimum).</summary>
    private void UpdateShapeTrackHeight()
    {
        if (_outer == null) return;
        const double horizontalScrollBar = 12;
        double h = Math.Floor(_outer.ActualHeight - horizontalScrollBar - FixedHeight);
        h = Math.Max(MinShapeHeight, h);
        if (Math.Abs(h - ShapeTrackHeight) >= 1) ShapeTrackHeight = h;
    }

    /// <summary>Call after any project change.</summary>
    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    private double Pps => PixelsPerSecond;
    public double TimeToX(double t) => X0 + t * Pps;
    public double XToTime(double x) => Math.Max(0, (x - X0) / Pps);

    private void UpdateLayoutCache()
    {
        _layout = Project != null ? TimelineMath.Layout(Project.VideoClips) : new List<VideoClipLayout>();
        _voiceSegments = Project != null ? VoiceMath.Layout(Project, _layout) : new List<VoiceSegment>();
        _cameraSegments = Project != null ? CameraMath.Layout(Project, _layout) : new List<CameraSegment>();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double end = Project != null ? TimelineMath.ContentEnd(Project) : 0;
        double viewport = _scroll?.ViewportWidth ?? 0;
        double width = X0 + end * Pps + Math.Max(240, viewport * 0.4);
        return new Size(Math.Max(width, viewport), TotalHeight);
    }

    /// <summary>Zoom so that the whole content fits the visible width.</summary>
    public void ZoomToFit()
    {
        if (Project == null || _scroll == null) return;
        double end = Math.Max(1, TimelineMath.ContentEnd(Project));
        PixelsPerSecond = Math.Clamp((_scroll.ViewportWidth - X0 - 60) / end, MinPps, MaxPps);
        _scroll.ScrollToHorizontalOffset(0);
    }

    /// <summary>Keeps the playhead visible (used during playback).</summary>
    public void EnsureVisible(double t)
    {
        if (_scroll == null) return;
        double x = TimeToX(t);
        if (x < _scroll.HorizontalOffset + 20 || x > _scroll.HorizontalOffset + _scroll.ViewportWidth - 40)
            _scroll.ScrollToHorizontalOffset(Math.Max(0, x - _scroll.ViewportWidth * 0.25));
    }

    // =====================================================================
    //  Rendering
    // =====================================================================

    protected override void OnRender(DrawingContext dc)
    {
        UpdateLayoutCache();
        double w = ActualWidth;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, TotalHeight)); // hit-testable background
        dc.DrawRectangle(RulerBg, null, new Rect(0, 0, w, RulerHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, VideoTop, w, VideoHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, CameraTop, w, CameraHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, ZoomTop, w, ZoomHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, TextTop, w, TextHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, ShapeTop, w, ShapeHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, VoiceTop, w, VoiceHeight));
        dc.DrawRectangle(TrackBg, null, new Rect(0, AudioTop, w, AudioHeight));

        // visible time range (only draw what can be seen)
        double viewL = _scroll?.HorizontalOffset ?? 0;
        double viewR = viewL + (_scroll?.ViewportWidth ?? w);

        DrawRuler(dc, viewL, viewR, dip);

        var p = Project;
        if (p == null) return;

        if (p.VideoClips.Count == 0)
            DrawHint(dc, L.T("Record the screen or import a video to start editing"), VideoTop, VideoHeight, dip, viewL);
        if (p.TextClips.Count == 0)
            DrawHint(dc, L.T("Double-click here to add a text box"), TextTop, TextHeight, dip, viewL);
        if (p.ShapeClips.Count == 0)
            DrawHint(dc, L.T("Double-click here to draw a rectangle, ellipse, arrow or spotlight"), ShapeTop, ShapeHeight, dip, viewL);
        if (p.AudioClips.Count == 0)
            DrawHint(dc, L.T("Double-click or drop MP3 files here to add background music"), AudioTop, AudioHeight, dip, viewL);
        if (p.VoiceClips.Count == 0)
            DrawHint(dc, L.T("Switch on 'Voice track' when selecting the recording area to record your microphone here"), VoiceTop, VoiceHeight, dip, viewL);
        if (p.ZoomClips.Count == 0)
            DrawHint(dc, L.T("Zoom: double-click to add a zoom – or use 'Auto zoom' in the track header to zoom on every click"), ZoomTop, ZoomHeight, dip, viewL);
        if (p.CameraClips.Count == 0)
            DrawHint(dc, L.T("Switch on 'Camera' when selecting the recording area to record yourself here (picture-in-picture)"), CameraTop, CameraHeight, dip, viewL);

        // ---- video ----
        foreach (var l in _layout)
        {
            if (_op == Op.ReorderVideo && l.Clip == _dragItem) continue;
            DrawVideoClip(dc, l, TimeToX(l.Start), dip, viewL, viewR, ghost: false);
        }
        DrawTransitions(dc, dip);

        // ---- camera ----
        foreach (var seg in _cameraSegments) DrawCameraSegment(dc, seg, dip, viewL, viewR);
        if (p.CameraMuted && p.CameraClips.Count > 0)
        {
            dc.DrawRectangle(MutedVeil, null, new Rect(viewL, CameraTop, viewR - viewL, CameraHeight));
            var mt = Label(L.T("Camera track muted – no overlay in preview and export"), Math.Max(1, viewR - viewL - 24), 11.5, DimText, dip, bold: true);
            dc.DrawText(mt, new Point(viewL + 12, CameraTop + (CameraHeight - mt.Height) / 2));
        }

        // ---- zoom ----
        foreach (var z in p.ZoomClips) DrawZoomClip(dc, z, dip);

        // ---- text ----
        foreach (var t in p.TextClips) DrawTextClip(dc, t, dip);
        UpdateShapeLanes();
        foreach (var (sh, lane) in _shapeLanes) DrawShapeClip(dc, sh, ShapeRect(sh, lane), dip);

        // ---- audio ----
        foreach (var a in p.AudioClips) DrawAudioClip(dc, a, dip, viewL, viewR);
        foreach (var seg in _voiceSegments) DrawVoiceSegment(dc, seg, dip, viewL, viewR);
        DrawAutomation(dc, dip, viewL, viewR);

        // ---- reorder feedback ----
        if (_op == Op.ReorderVideo && _dragItem is VideoClip dragged)
        {
            var l = _layout.First(x => x.Clip == dragged);
            double ghostX = TimeToX(l.Start) + (_lastPoint.X - _downPoint.X);
            if (_gap > 0)
            {
                // opening a gap: the hatched area becomes a black clip when the mouse is released
                var gr = new Rect(TimeToX(l.Start), VideoTop + 2, _gap * Pps, VideoHeight - 4);
                dc.DrawRectangle(GapFill, GapPen, gr);
                var gl = Label(L.F("Black clip  {0:0.0}s", _gap), Math.Max(1, gr.Width - 8), 11, Brushes.White, dip, bold: true);
                if (gr.Width > 40) dc.DrawText(gl, new Point(gr.Left + 5, gr.Top + 4));
                ghostX = gr.Right;
            }
            dc.PushOpacity(0.75);
            DrawVideoClip(dc, l, ghostX, dip, viewL, viewR, ghost: true);
            dc.Pop();
            if (_gap <= 0)
            {
                double insertX = InsertionX(_reorderTarget, dragged);
                dc.DrawLine(InsertPen, new Point(insertX, VideoTop - 3), new Point(insertX, VideoTop + VideoHeight + 3));
            }
        }

        // ---- moving a voice clip ----
        if (_op == Op.MoveVoice && _dragVoice != null)
        {
            var (start, len, _) = VoiceMoveRange(_dragVoice);
            double ns = _voiceMoveStart ?? start;
            var target = VoiceDropTarget(ns, len);
            if (target != null)
                dc.DrawRectangle(null, InsertPen, new Rect(TimeToX(target.Start), VideoTop + 1, Math.Max(2, target.Duration * Pps), VideoHeight - 2));
            var gr = new Rect(TimeToX(ns), VoiceTop + 3, Math.Max(2, len * Pps), VoiceHeight - 6);
            dc.DrawRoundedRectangle(VoiceOverhang, SelectedPen, gr, 5, 5);
            var gl = Label(_voiceMoveSync ? L.T("In sync with the picture") : $"{TimelineControl.FormatTime(ns, true)}", Math.Max(1, gr.Width - 8), 10.5, Brushes.White, dip);
            if (gr.Width > 40) dc.DrawText(gl, new Point(gr.Left + 5, gr.Top + 2));
        }

        if (_snapTime is double st)
        {
            double sx = TimeToX(st);
            dc.DrawLine(SnapPen, new Point(sx, RulerHeight), new Point(sx, TotalHeight));
        }

        // ---- playhead ----
        double px = Math.Round(TimeToX(Playhead)) + 0.5;
        dc.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, TotalHeight));
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(px - 7, 0), true, true);
            g.LineTo(new Point(px + 7, 0), true, false);
            g.LineTo(new Point(px + 7, 10), true, false);
            g.LineTo(new Point(px, 17), true, false);
            g.LineTo(new Point(px - 7, 10), true, false);
        }
        head.Freeze();
        dc.DrawGeometry(PlayheadBrush, null, head);
    }

    private void DrawHint(DrawingContext dc, string text, double top, double height, double dip, double viewL)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFace, 12, HintBrush, dip);
        dc.DrawText(ft, new Point(viewL + X0 + 8, top + (height - ft.Height) / 2));
    }

    private static readonly double[] TickSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200];

    private void DrawRuler(DrawingContext dc, double viewL, double viewR, double dip)
    {
        double major = TickSteps.FirstOrDefault(s => s * Pps >= 90, 1200);
        double minor = major / (major is 15 or 30 or 300 ? 3 : major >= 1 && major is 2 or 20 or 120 or 1200 ? 4 : 5);
        var tickPen = new Pen(TickBrush, 1);
        tickPen.Freeze();
        double t0 = Math.Floor(XToTime(viewL) / minor) * minor;
        double t1 = XToTime(viewR) + minor;
        int i = 0;
        for (double t = t0; t <= t1 && i < 5000; t += minor, i++)
        {
            double x = Math.Round(TimeToX(t)) + 0.5;
            bool isMajor = Math.Abs(t / major - Math.Round(t / major)) < 1e-6;
            dc.DrawLine(tickPen, new Point(x, isMajor ? 12 : 20), new Point(x, RulerHeight));
            if (isMajor)
            {
                var ft = new FormattedText(FormatTime(t, major < 1), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiFace, 10.5, LabelBrush, dip);
                dc.DrawText(ft, new Point(x + 4, 2));
            }
        }
        dc.DrawLine(tickPen, new Point(0, RulerHeight - 0.5), new Point(ActualWidth, RulerHeight - 0.5));

        // chapter markers: flag + title in the ruler, thin line through all tracks is drawn with the playhead layer
        if (Project != null)
            foreach (var m in Project.Markers)
            {
                double x = Math.Round(TimeToX(m.Time)) + 0.5;
                if (x < viewL - 200 || x > viewR + 10) continue;
                bool sel = SelectedItem == m;
                var flag = new StreamGeometry();
                using (var g = flag.Open())
                {
                    g.BeginFigure(new Point(x, 2), true, true);
                    g.LineTo(new Point(x + 9, 6), true, false);
                    g.LineTo(new Point(x, 10), true, false);
                }
                dc.DrawGeometry(MarkerBrush, sel ? SelectedPen : null, flag);
                dc.DrawLine(new Pen(MarkerBrush, sel ? 2 : 1), new Point(x, 2), new Point(x, RulerHeight));
                var ft = Label(m.Title, 160, 10.5, MarkerBrush, dip, bold: true);
                dc.DrawText(ft, new Point(x + 11, 12));
            }
    }

    private void DrawZoomClip(DrawingContext dc, ZoomClip z, double dip)
    {
        var r = new Rect(TimeToX(z.Start), ZoomTop + 3, Math.Max(2, z.Duration * Pps), ZoomHeight - 6);
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(ZoomFill, null, shape);
        dc.PushClip(shape);
        // ramps: zooming in / out
        double ramp = Math.Min(z.Ease, z.Duration / 2) * Pps;
        if (ramp > 1)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(r.Left, r.Bottom), true, true);
                c.LineTo(new Point(r.Left + ramp, r.Top), true, false);
                c.LineTo(new Point(r.Right - ramp, r.Top), true, false);
                c.LineTo(new Point(r.Right, r.Bottom), true, false);
            }
            dc.DrawGeometry(ZoomRamp, null, g);
        }
        if (r.Width > 30)
        {
            var ft = Label($"🔍 {z.Scale:0.0#}×{(z.IsAuto ? "  " + L.T("auto") : "")}", r.Width - 10, 11, Brushes.White, dip, bold: true);
            dc.DrawText(ft, new Point(r.Left + 6, r.Top + (r.Height - ft.Height) / 2));
        }
        dc.Pop();
        bool selected = SelectedItem == z;
        dc.DrawGeometry(null, selected ? SelectedPen : ZoomPen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    public static string FormatTime(double t, bool fraction)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, t));
        string s = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes}:{ts.Seconds:00}";
        return fraction ? s + "." + (ts.Milliseconds / 100) : s;
    }

    private FormattedText Label(string text, double maxWidth, double size, Brush brush, double dip, bool bold = false)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? UiBold : UiFace, size, brush, dip)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        return ft;
    }

    private void DrawVideoClip(DrawingContext dc, VideoClipLayout l, double x, double dip, double viewL, double viewR, bool ghost)
    {
        double w = Math.Max(2, l.Duration * Pps);
        var r = new Rect(x, VideoTop + 2, w, VideoHeight - 4);
        if (r.Right < viewL - 50 || r.Left > viewR + 50) return;
        var clip = l.Clip;
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(clip.IsBlack ? BlackClipFill : VideoFill, null, shape);

        // filmstrip
        dc.PushClip(shape);
        var strip = clip.IsBlack ? null : FilmstripProvider?.Invoke(clip.SourceId);
        double headerH = 18;
        if (strip != null && strip.Frames.Count > 0)
        {
            double th = r.Height - headerH;
            double tw = th * strip.Aspect;
            double start = Math.Max(r.Left, viewL - tw);
            // align tiles to clip start so they don't "swim" while scrolling
            double first = r.Left + Math.Floor((start - r.Left) / tw) * tw;
            for (double tx = first; tx < Math.Min(r.Right, viewR + tw); tx += tw)
            {
                double srcT = clip.In + (tx - r.Left) / Pps;
                var frame = strip.FrameAt(srcT);
                if (frame != null) dc.DrawImage(frame, new Rect(tx, r.Top + headerH, tw, th));
            }
        }
        // recorded sound (system audio + microphone) as a waveform strip along the bottom
        var clipWave = clip.HasAudio ? WaveformProvider?.Invoke(clip.SourceId) : null;
        if (clipWave != null)
        {
            const double stripH = 18;
            double top = r.Bottom - stripH, mid = top + stripH / 2;
            dc.DrawRectangle(ClipWaveBg, null, new Rect(r.Left, top, r.Width, stripH));
            double x0 = Math.Max(r.Left, viewL), x1 = Math.Min(r.Right, viewR);
            var wg = new StreamGeometry();
            using (var c = wg.Open())
            {
                for (double wx = x0; wx < x1; wx += 2)
                {
                    double tA = clip.In + (wx - r.Left) / Pps, tB = clip.In + (wx + 2 - r.Left) / Pps;
                    double h = Math.Max(0.4, clipWave.PeakBetween(tA, tB) * (stripH / 2 - 1));
                    c.BeginFigure(new Point(wx, mid - h), true, true);
                    c.LineTo(new Point(wx + 1.4, mid - h), false, false);
                    c.LineTo(new Point(wx + 1.4, mid + h), false, false);
                    c.LineTo(new Point(wx, mid + h), false, false);
                }
            }
            wg.Freeze();
            dc.DrawGeometry(WaveBrush, null, wg);
        }
        // recorded mouse clicks as small coloured dots
        if (!clip.IsBlack && Project is { ShowClicks: true } proj && proj.FindSource(clip.SourceId) is { Clicks.Count: > 0 } clickSrc)
        {
            foreach (var c in clickSrc.Clicks)
            {
                if (c.T < clip.In || c.T >= clip.Out) continue;
                double cx = r.Left + (c.T - clip.In) * Pps;
                if (cx < viewL - 10 || cx > viewR + 10) continue;
                var brush = new SolidColorBrush(TextBoxRenderer.ParseColor(proj.ClickColor(c.Kind), Colors.White));
                brush.Freeze();
                dc.DrawEllipse(brush, ClickDotPen, new Point(cx, r.Top + headerH + 7), 4, 4);
            }
        }
        dc.DrawRectangle(clip.IsBlack ? BlackClipHeader : VideoHeader, null, new Rect(r.Left, r.Top, r.Width, headerH));
        if (w > 30)
        {
            var name = Label(clip.IsBlack ? L.F("Black   {0:0.0}s", clip.Duration) : $"{clip.SourceName}   {clip.Duration:0.0}s", w - 12, 11,
                clip.IsBlack ? DimText : Brushes.White, dip);
            dc.DrawText(name, new Point(r.Left + 6, r.Top + 2));
        }
        dc.Pop();

        bool selected = SelectedItem == clip;
        dc.DrawGeometry(null, selected || ghost ? SelectedPen : VideoPen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    private static void DrawTrimHandles(DrawingContext dc, Rect r)
    {
        var b = Brushes.White;
        dc.DrawRoundedRectangle(b, null, new Rect(r.Left + 2, r.Top + r.Height / 2 - 10, 3, 20), 1.5, 1.5);
        dc.DrawRoundedRectangle(b, null, new Rect(r.Right - 5, r.Top + r.Height / 2 - 10, 3, 20), 1.5, 1.5);
    }

    private Rect TransitionMarkerRect(int i)
    {
        var l = _layout[i];
        double cx = TimeToX(l.Start + l.TransitionIn / 2);
        return new Rect(cx - 11, VideoTop + VideoHeight - 26, 22, 22);
    }

    private void DrawTransitions(DrawingContext dc, double dip)
    {
        for (int i = 1; i < _layout.Count; i++)
        {
            var l = _layout[i];
            if (_op == Op.ReorderVideo) break;
            if (l.TransitionIn > 0)
            {
                var r = new Rect(TimeToX(l.Start), VideoTop + 20, Math.Max(2, l.TransitionIn * Pps), VideoHeight - 24);
                dc.DrawRectangle(TransitionFill, null, r);
            }
            var m = TransitionMarkerRect(i);
            bool active = l.TransitionIn > 0;
            bool hover = _hoverMarker == i;
            dc.DrawEllipse(active ? MarkerActiveFill : MarkerFill, MarkerPen, new Point(m.X + m.Width / 2, m.Y + m.Height / 2),
                hover ? 12 : 10, hover ? 12 : 10);
            var glyph = new FormattedText(active ? "\uE8AB" : "\uE710", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, IconFace, 10, Brushes.White, dip);
            dc.DrawText(glyph, new Point(m.X + (m.Width - glyph.Width) / 2, m.Y + (m.Height - glyph.Height) / 2));
        }
    }

    private void DrawTextClip(DrawingContext dc, TextClip t, double dip)
    {
        var r = new Rect(TimeToX(t.Start), TextTop + 3, Math.Max(2, t.Duration * Pps), TextHeight - 6);
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(TextFill, null, shape);
        dc.PushClip(shape);
        var swatch = new SolidColorBrush(TextBoxRenderer.ParseColor(t.Background, Colors.Black));
        dc.DrawRectangle(swatch, null, new Rect(r.Left, r.Top, 6, r.Height));
        // fade ramps
        DrawFadeRamps(dc, r, t.FadeIn, t.FadeOut, t.Duration);
        if (r.Width > 24)
        {
            var first = (t.Text ?? "").Replace("\r", "").Split('\n')[0];
            var ft = Label((first.Length > 0 ? first : "(empty)"), r.Width - 18, 12, Brushes.White, dip, bold: true);
            dc.DrawText(ft, new Point(r.Left + 12, r.Top + (r.Height - ft.Height) / 2));
        }
        dc.Pop();
        bool selected = SelectedItem == t;
        dc.DrawGeometry(null, selected ? SelectedPen : TextPen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    // ---------------- shape lanes ----------------
    // Shapes may overlap in time (e.g. a circle and an arrow at once). Overlapping clips are spread
    // over sub-lanes of the shape track, assigned greedily in start-time order.

    private List<(ShapeClip Clip, int Lane)> _shapeLanes = new();
    private int _shapeLaneCount = 1;

    private void UpdateShapeLanes()
    {
        var result = new List<(ShapeClip, int)>();
        var laneEnds = new List<double>();
        if (Project != null)
        {
            foreach (var sh in Project.ShapeClips.OrderBy(x => x.Start)) // stable: equal starts keep their order
            {
                int lane = laneEnds.FindIndex(end => end <= sh.Start + 0.0005);
                if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(sh.End); }
                else laneEnds[lane] = sh.End;
                result.Add((sh, lane));
            }
        }
        _shapeLanes = result;
        _shapeLaneCount = Math.Max(1, laneEnds.Count);
    }

    private Rect ShapeRect(ShapeClip sh, int lane)
    {
        double laneH = (ShapeHeight - 6) / _shapeLaneCount;
        double gap = _shapeLaneCount > 1 ? 1.5 : 0;
        return new Rect(TimeToX(sh.Start), ShapeTop + 3 + lane * laneH, Math.Max(2, sh.Duration * Pps), Math.Max(3, laneH - gap));
    }

    // ---------------- music volume automation ----------------

    private static readonly Color AutoColor = Color.FromRgb(0xFF, 0xD8, 0x4D);
    private static readonly Pen AutoPen = P(new Pen(new SolidColorBrush(AutoColor), 1.8) { LineJoin = PenLineJoin.Round });
    private static readonly Pen AutoUnityPen = P(new Pen(new SolidColorBrush(Color.FromArgb(70, 0xFF, 0xD8, 0x4D)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Brush AutoArea = F(new SolidColorBrush(Color.FromArgb(28, 0xFF, 0xD8, 0x4D)));
    private static readonly Brush AutoPointFill = F(new SolidColorBrush(AutoColor));
    private static readonly Pen AutoPointPen = P(new Pen(new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)), 1.5));
    private static readonly Brush AutoLabelBg = F(new SolidColorBrush(Color.FromArgb(230, 0x17, 0x1A, 0x20)));

    private VolumePoint? _autoPoint, _hoverPoint;
    private double _autoOrigTime;

    private double AutoTop => AudioTop + 6;
    private double AutoBottom => AudioTop + AudioHeight - 6;
    /// <summary>Level 0 … 200 % mapped linearly onto the music track; 100 % is the middle.</summary>
    private double LevelToY(double level) => AutoBottom - (AutoBottom - AutoTop) * level / VolumePoint.MaxLevel;
    private double YToLevel(double y) => Math.Clamp((AutoBottom - y) / (AutoBottom - AutoTop) * VolumePoint.MaxLevel, 0, VolumePoint.MaxLevel);

    /// <summary>Snaps to 100 % (unchanged volume) when close; Alt disables snapping.</summary>
    private static double SnapLevel(double level) =>
        !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && Math.Abs(level - 1) < 0.05 ? 1 : Math.Round(level, 2);

    private VolumePoint? HitAutoPoint(Point p)
    {
        if (Project == null) return null;
        foreach (var pt in Project.MusicAutomation)
            if (Math.Abs(TimeToX(pt.Time) - p.X) <= 7 && Math.Abs(LevelToY(pt.Level) - p.Y) <= 7) return pt;
        return null;
    }

    private VolumePoint? AddAutoPoint(double time, double level)
    {
        if (Project == null) return null;
        var pt = new VolumePoint { Time = time, Level = level };
        Project.MusicAutomation.Add(pt);
        return pt;
    }

    private void DrawAutomation(DrawingContext dc, double dip, double viewL, double viewR)
    {
        var proj = Project;
        if (proj == null) return;
        double unity = Math.Round(LevelToY(1)) + 0.5;
        dc.DrawLine(AutoUnityPen, new Point(viewL, unity), new Point(viewR, unity));
        var pts = VolumeAutomation.Sorted(proj.MusicAutomation);
        if (pts.Count == 0) return;

        // the curve over the whole track: flat before the first and after the last point
        double left = Math.Min(viewL, TimeToX(pts[0].Time)), right = Math.Max(viewR, TimeToX(pts[^1].Time));
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var c = line.Open())
        using (var a = area.Open())
        {
            var first = new Point(left, LevelToY(pts[0].Level));
            c.BeginFigure(first, false, false);
            a.BeginFigure(new Point(left, AutoBottom), true, true);
            a.LineTo(first, false, false);
            foreach (var pt in pts)
            {
                var q = new Point(TimeToX(pt.Time), LevelToY(pt.Level));
                c.LineTo(q, true, true);
                a.LineTo(q, false, false);
            }
            var last = new Point(right, LevelToY(pts[^1].Level));
            c.LineTo(last, true, true);
            a.LineTo(last, false, false);
            a.LineTo(new Point(right, AutoBottom), false, false);
        }
        line.Freeze();
        area.Freeze();
        dc.DrawGeometry(AutoArea, null, area);
        dc.DrawGeometry(null, AutoPen, line);

        foreach (var pt in pts)
        {
            var q = new Point(TimeToX(pt.Time), LevelToY(pt.Level));
            if (q.X < viewL - 10 || q.X > viewR + 10) continue;
            bool active = pt == _autoPoint || pt == _hoverPoint;
            dc.DrawEllipse(AutoPointFill, AutoPointPen, q, active ? 5.5 : 4, active ? 5.5 : 4);
            if (active)
            {
                var ft = new FormattedText($"{pt.Level * 100:0} %", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiBold, 11, Brushes.White, dip);
                double ly = q.Y - ft.Height - 8 < AudioTop ? q.Y + 8 : q.Y - ft.Height - 8;
                var bg = new Rect(q.X + 8, ly - 1, ft.Width + 10, ft.Height + 2);
                dc.DrawRoundedRectangle(AutoLabelBg, null, bg, 4, 4);
                dc.DrawText(ft, new Point(bg.X + 5, ly));
            }
        }
    }

    // ---------------- camera track ----------------

    private List<CameraSegment> _cameraSegments = new();
    private CameraSegment? _dragCamera;

    private Rect CameraRect(CameraSegment seg) =>
        new(TimeToX(seg.Start), CameraTop + 3, Math.Max(2, seg.Duration * Pps), CameraHeight - 6);

    private void DrawCameraSegment(DrawingContext dc, CameraSegment seg, double dip, double viewL, double viewR)
    {
        var r = CameraRect(seg);
        if (r.Right < viewL - 50 || r.Left > viewR + 50) return;
        var c = seg.Camera;
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(CameraFill, null, shape);
        dc.PushClip(shape);

        // small camera pictures along the clip
        var strip = FilmstripProvider?.Invoke(CameraStripKey(c.SourceId));
        if (strip != null && strip.Frames.Count > 0)
        {
            double th = r.Height - 2, tw = Math.Max(8, th * strip.Aspect);
            double first = Math.Max(r.Left, viewL - tw);
            double startX = r.Left + Math.Floor((first - r.Left) / tw) * tw;
            for (double tx = startX; tx < Math.Min(r.Right, viewR + tw); tx += tw)
            {
                var frame = strip.FrameAt(seg.CamIn + (tx - r.Left) / Pps);
                if (frame != null) dc.DrawImage(frame, new Rect(tx, r.Top + 1, tw, th));
            }
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), null, r);
        }
        if (c.Hidden) dc.DrawRectangle(CameraHiddenHatch, null, r);
        DrawFadeRamps(dc, r, c.Hidden ? 0 : c.FadeIn, c.Hidden ? 0 : c.FadeOut, seg.Duration);
        if (r.Width > 30)
        {
            string glyph = c.Hidden ? "\uED1A" : "\uE714";
            var icon = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, IconFace, 11, Brushes.White, dip);
            var bg = new Rect(r.Left + 3, r.Top + 3, Math.Min(r.Width - 6, 18), 16);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, bg, 3, 3);
            dc.DrawText(icon, new Point(bg.Left + (bg.Width - icon.Width) / 2, bg.Top + (bg.Height - icon.Height) / 2));
            if (r.Width > 70)
            {
                string text = c.Hidden ? L.T("Hidden") : c.Shape switch { CameraShape.Circle => L.T("Camera ○"), CameraShape.Rounded => L.T("Camera ▢"), _ => L.T("Camera □") };
                var ft = Label(text, r.Width - 30, 10.5, Brushes.White, dip, bold: true);
                var tb = new Rect(r.Left + 24, r.Top + 3, ft.Width + 8, 16);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, tb, 3, 3);
                dc.DrawText(ft, new Point(tb.Left + 4, tb.Top + (16 - ft.Height) / 2));
            }
        }
        dc.Pop();

        bool selected = SelectedItem == c;
        dc.DrawGeometry(null, selected ? SelectedPen : CameraPen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    /// <summary>Filmstrip key of the camera file of a recording.</summary>
    public static string CameraStripKey(string sourceId) => "cam:" + sourceId;

    // ---------------- voice track ----------------

    private List<VoiceSegment> _voiceSegments = new();

    private Rect VoiceRect(VoiceSegment seg) =>
        new(TimeToX(seg.Start), VoiceTop + 3, Math.Max(2, seg.Duration * Pps), VoiceHeight - 6);

    private void DrawVoiceSegment(DrawingContext dc, VoiceSegment seg, double dip, double viewL, double viewR)
    {
        var r = VoiceRect(seg);
        if (r.Right < viewL - 50 || r.Left > viewR + 50) return;
        var v = seg.Voice;
        if (_op == Op.MoveVoice && _dragVoice?.Voice == v) dc.PushOpacity(0.35);
        // a freely placed voice that reaches beyond its clip: the cut-off part is shown faintly
        if (seg.FullStart < seg.Start - 0.001)
            dc.DrawRectangle(VoiceOverhang, null, new Rect(TimeToX(seg.FullStart), r.Top + 6, (seg.Start - seg.FullStart) * Pps, r.Height - 12));
        if (seg.FullEnd > seg.End + 0.001)
            dc.DrawRectangle(VoiceOverhang, null, new Rect(r.Right, r.Top + 6, (seg.FullEnd - seg.End) * Pps, r.Height - 12));
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(VoiceFill, null, shape);
        dc.PushClip(shape);

        // waveform of exactly the microphone stream
        var wave = WaveformProvider?.Invoke(v.WaveformKey);
        double mid = r.Top + 9 + (r.Height - 9) / 2, amp = (r.Height - 12) / 2;
        if (wave != null)
        {
            double x0 = Math.Max(r.Left, viewL), x1 = Math.Min(r.Right, viewR);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                for (double wx = x0; wx < x1; wx += 2)
                {
                    double tA = seg.SrcIn + (wx - r.Left) / Pps, tB = seg.SrcIn + (wx + 2 - r.Left) / Pps;
                    double h = Math.Max(0.5, wave.PeakBetween(tA, tB) * amp * Math.Min(1.4, v.Volume + 0.2));
                    c.BeginFigure(new Point(wx, mid - h), true, true);
                    c.LineTo(new Point(wx + 1.4, mid - h), false, false);
                    c.LineTo(new Point(wx + 1.4, mid + h), false, false);
                    c.LineTo(new Point(wx, mid + h), false, false);
                }
            }
            g.Freeze();
            dc.DrawGeometry(VoiceWave, null, g);
        }
        DrawFadeRamps(dc, r, v.FadeIn, v.FadeOut, seg.Duration);
        if (r.Width > 40)
        {
            string fx = v.HasEnhancement ? $"   ✦ {L.T(v.Enhance!.Preset)}" : "";
            var ft = Label($"{L.T(v.IsSynced ? "Voice" : "Voice (moved)")}   {Math.Round(v.Volume * 100)} %{fx}", r.Width - 12, 10.5, Brushes.White, dip);
            dc.DrawText(ft, new Point(r.Left + 6, r.Top + 1));
        }
        dc.Pop();

        // dotted link line to the video clip it belongs to
        double lx = Math.Round(r.Left) + 0.5;
        dc.DrawLine(VoiceLinkPen, new Point(lx, VideoTop + VideoHeight), new Point(lx, r.Top));

        bool selected = SelectedItem == v;
        dc.DrawGeometry(null, selected ? SelectedPen : VoicePen, shape);
        if (selected) DrawTrimHandles(dc, r);
        if (_op == Op.MoveVoice && _dragVoice?.Voice == v) dc.Pop();
    }

    private void DrawShapeClip(DrawingContext dc, ShapeClip sh, Rect r, double dip)
    {
        var shape = new RectangleGeometry(r, Math.Min(5, r.Height / 2), Math.Min(5, r.Height / 2));
        dc.DrawGeometry(ShapeFill, null, shape);
        dc.PushClip(shape);
        // colour chip: the shape's own colour (dim colour for spotlights)
        var chip = new SolidColorBrush(TextBoxRenderer.ParseColor(sh.IsSpotlight ? sh.FillColor : sh.StrokeColor, Colors.White));
        chip.Freeze();
        dc.DrawRectangle(chip, null, new Rect(r.Left, r.Top, 6, r.Height));
        DrawFadeRamps(dc, r, sh.FadeIn, sh.FadeOut, sh.Duration);
        if (r.Width > 30 && r.Height >= 14)
        {
            // small icon of the figure + its name (scaled down in narrow lanes)
            var info = ShapeCatalog.Get(sh.Kind);
            var icon = Geometry.Parse(info.Icon).Clone();
            double k = Math.Min(1, (r.Height - 4) / 16);
            icon.Transform = new MatrixTransform(k, 0, 0, k, r.Left + 12, r.Top + (r.Height - 16 * k) / 2);
            icon.Freeze();
            if (info.IconFilled) dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(170, 0xC8, 0xCE, 0xDA)), null, icon);
            else dc.DrawGeometry(null, ShapeIconPen, icon);
            if (r.Width > 52 && r.Height >= 16)
            {
                var ft = Label(info.DisplayName, r.Width - 42, r.Height >= 26 ? 12 : 10.5, Brushes.White, dip, bold: true);
                dc.DrawText(ft, new Point(r.Left + 34, r.Top + (r.Height - ft.Height) / 2));
            }
        }
        dc.Pop();
        bool selected = SelectedItem == sh;
        dc.DrawGeometry(null, selected ? SelectedPen : ShapePen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    private static readonly Pen ShapeIconPen = P(new Pen(Brushes.White, 1.4) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    private void DrawFadeRamps(DrawingContext dc, Rect r, double fadeIn, double fadeOut, double duration)
    {
        double fi = Math.Min(fadeIn, duration / 2) * Pps, fo = Math.Min(fadeOut, duration / 2) * Pps;
        if (fi < 2 && fo < 2) return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (fi >= 2)
            {
                c.BeginFigure(new Point(r.Left, r.Bottom), true, true);
                c.LineTo(new Point(r.Left + fi, r.Top), false, false);
                c.LineTo(new Point(r.Left, r.Top), false, false);
            }
            if (fo >= 2)
            {
                c.BeginFigure(new Point(r.Right, r.Bottom), true, true);
                c.LineTo(new Point(r.Right - fo, r.Top), false, false);
                c.LineTo(new Point(r.Right, r.Top), false, false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, g);
    }

    private void DrawAudioClip(DrawingContext dc, AudioClip a, double dip, double viewL, double viewR)
    {
        var r = new Rect(TimeToX(a.Start), AudioTop + 3, Math.Max(2, a.Duration * Pps), AudioHeight - 6);
        if (r.Right < viewL - 50 || r.Left > viewR + 50) return;
        var shape = new RectangleGeometry(r, 5, 5);
        dc.DrawGeometry(AudioFill, null, shape);
        dc.PushClip(shape);

        var wave = WaveformProvider?.Invoke(a.SourceId);
        double mid = r.Top + 10 + (r.Height - 10) / 2, amp = (r.Height - 14) / 2;
        if (wave != null)
        {
            double x0 = Math.Max(r.Left, viewL), x1 = Math.Min(r.Right, viewR);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                for (double x = x0; x < x1; x += 2)
                {
                    double tA = a.In + (x - r.Left) / Pps, tB = a.In + (x + 2 - r.Left) / Pps;
                    double h = Math.Max(0.5, wave.PeakBetween(tA, tB) * amp * Math.Min(1.4, a.Volume + 0.2));
                    c.BeginFigure(new Point(x, mid - h), true, true);
                    c.LineTo(new Point(x + 1.4, mid - h), false, false);
                    c.LineTo(new Point(x + 1.4, mid + h), false, false);
                    c.LineTo(new Point(x, mid + h), false, false);
                }
            }
            g.Freeze();
            dc.DrawGeometry(WaveBrush, null, g);
        }

        // volume envelope incl. fades
        double level = r.Bottom - 3 - (r.Height - 16) * Math.Min(1, a.Volume / 2) * 2 * 0.5;
        double fi = Math.Min(a.FadeIn, a.Duration / 2) * Pps, fo = Math.Min(a.FadeOut, a.Duration / 2) * Pps;
        var env = new StreamGeometry();
        using (var c = env.Open())
        {
            c.BeginFigure(new Point(r.Left, fi > 1 ? r.Bottom - 3 : level), false, false);
            c.LineTo(new Point(r.Left + fi, level), true, false);
            c.LineTo(new Point(r.Right - fo, level), true, false);
            c.LineTo(new Point(r.Right, fo > 1 ? r.Bottom - 3 : level), true, false);
        }
        env.Freeze();
        dc.DrawGeometry(null, EnvelopePen, env);

        if (r.Width > 30)
        {
            var ft = Label($"♫  {a.SourceName}   {Math.Round(a.Volume * 100)} %", r.Width - 12, 11, Brushes.White, dip);
            dc.DrawText(ft, new Point(r.Left + 6, r.Top + 1));
        }
        dc.Pop();
        bool selected = SelectedItem == a;
        dc.DrawGeometry(null, selected ? SelectedPen : AudioPen, shape);
        if (selected) DrawTrimHandles(dc, r);
    }

    // =====================================================================
    //  Hit testing
    // =====================================================================

    private enum Part { None, Body, LeftEdge, RightEdge, Transition }

    private readonly record struct Hit(object? Item, Part Part, TimelineTrack Track, int Index);

    private TimelineTrack TrackAt(double y) =>
        y < RulerHeight ? TimelineTrack.Ruler :
        y >= VideoTop && y < VideoTop + VideoHeight ? TimelineTrack.Video :
        y >= CameraTop && y < CameraTop + CameraHeight ? TimelineTrack.Camera :
        y >= ZoomTop && y < ZoomTop + ZoomHeight ? TimelineTrack.Zoom :
        y >= TextTop && y < TextTop + TextHeight ? TimelineTrack.Text :
        y >= ShapeTop && y < ShapeTop + ShapeHeight ? TimelineTrack.Shape :
        y >= VoiceTop && y < VoiceTop + VoiceHeight ? TimelineTrack.Voice :
        y >= AudioTop && y < AudioTop + AudioHeight ? TimelineTrack.Audio : TimelineTrack.None;

    private Hit HitTestAt(Point p)
    {
        UpdateLayoutCache();
        var track = TrackAt(p.Y);
        var proj = Project;
        if (proj == null) return new Hit(null, Part.None, track, -1);

        switch (track)
        {
            case TimelineTrack.Video:
                for (int i = 1; i < _layout.Count; i++)
                {
                    var m = TransitionMarkerRect(i);
                    m.Inflate(3, 3);
                    if (m.Contains(p)) return new Hit(_layout[i].Clip, Part.Transition, track, i);
                }
                // later clips are drawn on top → test in reverse order
                for (int i = _layout.Count - 1; i >= 0; i--)
                {
                    var l = _layout[i];
                    double x1 = TimeToX(l.Start), x2 = TimeToX(l.End);
                    if (p.X >= x1 && p.X <= x2)
                        return new Hit(l.Clip, EdgePart(p.X, x1, x2), track, i);
                }
                break;
            case TimelineTrack.Ruler:
                foreach (var m in proj.Markers.Reverse())
                {
                    double mx = TimeToX(m.Time);
                    if (p.X >= mx - 4 && p.X <= mx + 12) return new Hit(m, Part.Body, track, -1);
                }
                break;
            case TimelineTrack.Zoom:
                foreach (var z in proj.ZoomClips.Reverse())
                {
                    double x1 = TimeToX(z.Start), x2 = TimeToX(z.End);
                    if (p.X >= x1 && p.X <= x2) return new Hit(z, EdgePart(p.X, x1, x2), track, -1);
                }
                break;
            case TimelineTrack.Text:
                foreach (var t in proj.TextClips.Reverse())
                {
                    double x1 = TimeToX(t.Start), x2 = TimeToX(t.End);
                    if (p.X >= x1 && p.X <= x2) return new Hit(t, EdgePart(p.X, x1, x2), track, -1);
                }
                break;
            case TimelineTrack.Shape:
                UpdateShapeLanes();
                foreach (var (sh, lane) in Enumerable.Reverse(_shapeLanes))
                {
                    var r = ShapeRect(sh, lane);
                    r.Inflate(0, 1);
                    if (r.Contains(p)) return new Hit(sh, EdgePart(p.X, r.Left, r.Right), track, -1);
                }
                break;
            case TimelineTrack.Camera:
                for (int i = _cameraSegments.Count - 1; i >= 0; i--)
                {
                    var r = CameraRect(_cameraSegments[i]);
                    if (p.X >= r.Left && p.X <= r.Right) return new Hit(_cameraSegments[i].Camera, EdgePart(p.X, r.Left, r.Right), track, i);
                }
                break;
            case TimelineTrack.Voice:
                for (int i = _voiceSegments.Count - 1; i >= 0; i--)
                {
                    var r = VoiceRect(_voiceSegments[i]);
                    if (p.X >= r.Left && p.X <= r.Right) return new Hit(_voiceSegments[i].Voice, EdgePart(p.X, r.Left, r.Right), track, i);
                }
                break;
            case TimelineTrack.Audio:
                foreach (var a in proj.AudioClips.Reverse())
                {
                    double x1 = TimeToX(a.Start), x2 = TimeToX(a.End);
                    if (p.X >= x1 && p.X <= x2) return new Hit(a, EdgePart(p.X, x1, x2), track, -1);
                }
                break;
        }
        return new Hit(null, Part.None, track, -1);
    }

    private static Part EdgePart(double x, double x1, double x2)
    {
        double zone = Math.Min(EdgeZone, (x2 - x1) / 3);
        if (x - x1 <= zone) return Part.LeftEdge;
        if (x2 - x <= zone) return Part.RightEdge;
        return Part.Body;
    }

    // =====================================================================
    //  Mouse interaction
    // =====================================================================

    private enum Op { None, Scrub, PendingVideo, ReorderVideo, TrimVideoLeft, TrimVideoRight, MoveItem, TrimItemLeft, TrimItemRight, SelectOnly, TrimVoiceLeft, TrimVoiceRight, AutoPoint, PendingVoice, MoveVoice, TrimCameraLeft, TrimCameraRight, MoveMarker }

    private VoiceSegment? _dragVoice;
    private double? _origOffset;
    /// <summary>Length of the gap being opened in front of the dragged video clip (0 = normal reordering).</summary>
    private double _gap;
    private double? _voiceMoveStart;
    private bool _voiceMoveSync;

    private Op _op;
    private Point _downPoint, _lastPoint;
    private object? _dragItem;
    private double _origStart, _origDuration, _origIn, _origOut;
    private int _reorderTarget;
    private double? _snapTime;
    private int _hoverMarker = -1;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var p = e.GetPosition(this);
        _downPoint = _lastPoint = p;
        var hit = HitTestAt(p);

        // music volume automation: points can be dragged / double-clicked away, Ctrl+click adds a point
        if (hit.Track == TimelineTrack.Audio && Project != null)
        {
            var point = HitAutoPoint(p);
            if (point != null && e.ClickCount == 2)
            {
                Project.MusicAutomation.Remove(point);
                e.Handled = true;
                return;
            }
            if (point == null && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                point = AddAutoPoint(Snap(XToTime(p.X), null), SnapLevel(YToLevel(p.Y)));
            if (point != null)
            {
                _autoPoint = point;
                _autoOrigTime = point.Time;
                _op = Op.AutoPoint;
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }

        if (e.ClickCount == 2 && hit.Item is ChapterMarker dm)
        {
            Host?.RenameMarker(dm);
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && hit.Item == null)
        {
            if (hit.Track == TimelineTrack.Text) Host?.AddTextAt(XToTime(p.X));
            else if (hit.Track == TimelineTrack.Zoom) Host?.AddZoomAt(XToTime(p.X));
            else if (hit.Track == TimelineTrack.Ruler) Host?.AddMarkerAt(Snap(XToTime(p.X), null));
            else if (hit.Track == TimelineTrack.Shape)
            {
                double at = XToTime(p.X);
                var menu = ShapeMenu.Menu(this, k => Host?.AddShapeAt(at, k));
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
            else if (hit.Track == TimelineTrack.Audio) Host?.AddMusicAt(XToTime(p.X));
            e.Handled = true;
            return;
        }

        if (hit.Part == Part.Transition && hit.Item is VideoClip tc)
        {
            SelectedItem = tc;
            OpenTransitionMenu(tc);
            e.Handled = true;
            return;
        }

        if (hit.Item == null)
        {
            // ruler or empty space: move the playhead and scrub
            if (hit.Track != TimelineTrack.Ruler) SelectedItem = null;
            _op = Op.Scrub;
            SeekTo(XToTime(p.X));
            CaptureMouse();
            e.Handled = true;
            return;
        }

        SelectedItem = hit.Item;
        _dragItem = hit.Item;
        switch (hit.Item)
        {
            case VideoClip v:
                _origIn = v.In; _origOut = v.Out;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimVideoLeft, Part.RightEdge => Op.TrimVideoRight, _ => Op.PendingVideo };
                break;
            case TextClip t:
                _origStart = t.Start; _origDuration = t.Duration;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimItemLeft, Part.RightEdge => Op.TrimItemRight, _ => Op.MoveItem };
                break;
            case ZoomClip z:
                _origStart = z.Start; _origDuration = z.Duration;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimItemLeft, Part.RightEdge => Op.TrimItemRight, _ => Op.MoveItem };
                break;
            case ChapterMarker m:
                _origStart = m.Time; _origDuration = 0;
                _op = Op.MoveMarker;
                break;
            case ShapeClip sh:
                _origStart = sh.Start; _origDuration = sh.Duration;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimItemLeft, Part.RightEdge => Op.TrimItemRight, _ => Op.MoveItem };
                break;
            case VoiceClip vc when hit.Index >= 0 && hit.Index < _voiceSegments.Count:
                // the voice follows its video clip; it can be trimmed, split, deleted – and dragged to another place
                _dragVoice = _voiceSegments[hit.Index];
                _origIn = vc.In; _origOut = vc.Out; _origOffset = vc.Offset;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimVoiceLeft, Part.RightEdge => Op.TrimVoiceRight, _ => Op.PendingVoice };
                break;
            case AudioClip a:
                _origStart = a.Start; _origDuration = a.Duration; _origIn = a.In;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimItemLeft, Part.RightEdge => Op.TrimItemRight, _ => Op.MoveItem };
                break;
            case CameraClip cc when hit.Index >= 0 && hit.Index < _cameraSegments.Count:
                // the camera follows its video clip: it can be trimmed, split, hidden and deleted, but not moved
                _dragCamera = _cameraSegments[hit.Index];
                _origIn = cc.In; _origOut = cc.Out;
                _op = hit.Part switch { Part.LeftEdge => Op.TrimCameraLeft, Part.RightEdge => Op.TrimCameraRight, _ => Op.SelectOnly };
                break;
        }
        CaptureMouse();
        e.Handled = true;
    }

    private void SeekTo(double t)
    {
        double max = Project != null ? TimelineMath.ContentEnd(Project) : 0;
        Playhead = Math.Clamp(t, 0, Math.Max(0, max));
        UserSeeked?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);

        if (_op == Op.None || e.LeftButton != MouseButtonState.Pressed)
        {
            if (_op != Op.None) EndDrag();
            UpdateHoverCursor(p);
            return;
        }

        _lastPoint = p;
        double dt = (p.X - _downPoint.X) / Pps;
        _snapTime = null;

        switch (_op)
        {
            case Op.Scrub:
                SeekTo(XToTime(p.X));
                break;

            case Op.PendingVideo:
                if (Math.Abs(p.X - _downPoint.X) > 5 && Project?.VideoClips.Count > 0)
                {
                    _op = Op.ReorderVideo;
                    Cursor = Cursors.SizeAll;
                }
                break;

            case Op.ReorderVideo:
            {
                var dragged = (VideoClip)_dragItem!;
                _reorderTarget = ComputeInsertIndex(p.X, dragged);
                int from = Project!.VideoClips.IndexOf(dragged);
                _gap = 0;
                // dragging a clip to the right without passing the next clip (or with Shift) opens a gap
                // in front of it – it is filled with a black clip
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                if (dt > 0 && (shift || _reorderTarget == from || _reorderTarget == from + 1)
                    && _layout.FirstOrDefault(x => x.Clip == dragged) is { } dl)
                {
                    double gap = Snap(dl.Start + dt, dragged) - dl.Start;
                    if (gap * Pps >= 6 && gap >= TimelineMath.MinClipLength) _gap = Math.Min(gap, VideoClip.MaxBlackDuration);
                    else _snapTime = null;
                }
                break;
            }

            case Op.PendingVoice:
                if (Math.Abs(p.X - _downPoint.X) > 5 && _dragVoice != null)
                {
                    _op = Op.MoveVoice;
                    Cursor = Cursors.SizeAll;
                }
                break;

            case Op.MoveVoice when _dragVoice != null:
            {
                var (start, len, srcIn) = VoiceMoveRange(_dragVoice);
                double ns = Math.Max(0, start + dt);
                _voiceMoveSync = false;
                // snap back into sync with the picture (same recording) – otherwise to edges / playhead
                double best = SnapPixels / Pps;
                foreach (var l in _layout)
                {
                    if (l.Clip.IsBlack || l.Clip.SourceId != _dragVoice.Voice.SourceId) continue;
                    double synced = l.Start + (srcIn - l.Clip.In);
                    if (Math.Abs(synced - ns) < best && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                    { best = Math.Abs(synced - ns); ns = synced; _voiceMoveSync = true; _snapTime = synced; }
                }
                if (!_voiceMoveSync)
                {
                    double s1 = Snap(ns, _dragVoice.Voice);
                    double e1 = Snap(ns + len, _dragVoice.Voice);
                    ns = Math.Abs(s1 - ns) <= Math.Abs(e1 - (ns + len)) ? s1 : e1 - len;
                    ns = Math.Max(0, ns);
                }
                _voiceMoveStart = ns;
                break;
            }

            case Op.TrimVideoLeft when _dragItem is VideoClip v:
                v.In = Math.Clamp(_origIn + dt, 0, v.Out - TimelineMath.MinClipLength);
                break;

            case Op.TrimVideoRight when _dragItem is VideoClip v:
            {
                double maxOut = v.SourceDuration > 0 ? v.SourceDuration : double.MaxValue;
                var l = _layout.FirstOrDefault(x => x.Clip == v);
                double newOut = _origOut + dt;
                if (l != null)
                {
                    // snap the clip end (on the output timeline) to the playhead / other edges
                    double endT = l.Start + (newOut - v.In);
                    var snapped = Snap(endT, v);
                    newOut = v.In + (snapped - l.Start);
                }
                v.Out = Math.Clamp(newOut, v.In + TimelineMath.MinClipLength, maxOut);
                break;
            }

            case Op.MoveItem:
                MoveItem(dt);
                break;

            case Op.MoveMarker when _dragItem is ChapterMarker mk:
                mk.Time = Math.Max(0, Snap(_origStart + dt, mk));
                break;

            case Op.TrimItemLeft:
                TrimItemLeft(dt);
                break;

            case Op.TrimItemRight:
                TrimItemRight(dt);
                break;

            case Op.AutoPoint when _autoPoint != null && Project != null:
            {
                var sorted = VolumeAutomation.Sorted(Project.MusicAutomation);
                int i = sorted.IndexOf(_autoPoint);
                double minT = i > 0 ? sorted[i - 1].Time + 0.01 : 0;
                double maxT = i >= 0 && i < sorted.Count - 1 ? sorted[i + 1].Time - 0.01 : double.MaxValue;
                // Shift = change only the level (keep the time)
                double t = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? _autoOrigTime : Snap(XToTime(p.X), null);
                _autoPoint.Time = Math.Clamp(t, minT, Math.Max(minT, maxT));
                _autoPoint.Level = SnapLevel(YToLevel(p.Y));
                break;
            }
            case Op.TrimVoiceLeft when _dragItem is VoiceClip v && _dragVoice != null && _origOffset is double off0:
            {
                // freely placed voice: the start moves on the timeline, the end stays where it is
                double t = Snap(_dragVoice.Start + dt, v);
                double d = Math.Clamp(t - _dragVoice.FullStart, -_origIn, _origOut - TimelineMath.MinClipLength - _origIn);
                v.In = _origIn + d;
                v.Offset = off0 + d;
                break;
            }
            case Op.TrimVoiceRight when _dragItem is VoiceClip v && _dragVoice != null && _origOffset != null:
            {
                double t = Snap(_dragVoice.End + dt, v);
                double maxOut = Project?.FindSource(v.SourceId)?.Duration ?? double.MaxValue;
                v.Out = Math.Clamp(_origIn + (t - _dragVoice.FullStart), v.In + TimelineMath.MinClipLength, Math.Max(v.In + TimelineMath.MinClipLength, maxOut));
                break;
            }
            case Op.TrimCameraLeft when _dragItem is CameraClip cam && _dragCamera != null:
            {
                var l = _dragCamera.Clip;
                double t = Snap(l.Start + (Math.Max(_origIn, l.Clip.In) + dt - l.Clip.In), cam);
                cam.In = Math.Clamp(l.Clip.In + (t - l.Start), 0, cam.Out - TimelineMath.MinClipLength);
                break;
            }
            case Op.TrimCameraRight when _dragItem is CameraClip cam && _dragCamera != null:
            {
                var l = _dragCamera.Clip;
                double t = Snap(l.Start + (Math.Min(_origOut, l.Clip.Out) + dt - l.Clip.In), cam);
                double maxOut = Project?.FindSource(cam.SourceId)?.Duration ?? double.MaxValue;
                cam.Out = Math.Clamp(l.Clip.In + (t - l.Start), cam.In + TimelineMath.MinClipLength, Math.Max(cam.In + TimelineMath.MinClipLength, maxOut));
                break;
            }
            case Op.TrimVoiceLeft when _dragItem is VoiceClip v && _dragVoice != null:
            {
                // snap the visible start (timeline time) to playhead / clip edges, then map back to source time
                var l = _dragVoice.Clip;
                double t = Snap(l.Start + (_origIn + dt - l.Clip.In), v);
                v.In = Math.Clamp(l.Clip.In + (t - l.Start), 0, v.Out - TimelineMath.MinClipLength);
                break;
            }
            case Op.TrimVoiceRight when _dragItem is VoiceClip v && _dragVoice != null:
            {
                var l = _dragVoice.Clip;
                double t = Snap(l.Start + (_origOut + dt - l.Clip.In), v);
                double maxOut = Project?.FindSource(v.SourceId)?.Duration ?? double.MaxValue;
                v.Out = Math.Clamp(l.Clip.In + (t - l.Start), v.In + TimelineMath.MinClipLength, Math.Max(v.In + TimelineMath.MinClipLength, maxOut));
                break;
            }
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_op != Op.None) EndDrag();
    }

    private void EndDrag()
    {
        var op = _op;
        _op = Op.None;
        if (op == Op.ReorderVideo && _gap > 0 && _dragItem is VideoClip gv && Project != null)
        {
            Host?.InsertBlackClip(Project.VideoClips.IndexOf(gv), Math.Round(_gap, 2));
        }
        else if (op == Op.MoveVoice && _dragVoice != null && _voiceMoveStart is double ns && Project != null)
        {
            DropVoice(_dragVoice, ns, _voiceMoveSync);
        }
        else if (op == Op.ReorderVideo && _dragItem is VideoClip v && Project != null)
        {
            int from = Project.VideoClips.IndexOf(v);
            int to = _reorderTarget;
            if (to > from) to--; // index after removal
            to = Math.Clamp(to, 0, Project.VideoClips.Count - 1);
            if (from >= 0 && to != from) Project.VideoClips.Move(from, to);
        }
        _dragItem = null;
        _dragVoice = null;
        _dragCamera = null;
        _origOffset = null;
        _gap = 0;
        _voiceMoveStart = null;
        _voiceMoveSync = false;
        _autoPoint = null;
        _snapTime = null;
        Cursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Refresh();
    }

    private int ComputeInsertIndex(double x, VideoClip dragged)
    {
        // insertion index in the current list (0 … Count)
        for (int i = 0; i < _layout.Count; i++)
        {
            var l = _layout[i];
            double mid = TimeToX((l.Start + l.End) / 2);
            if (x < mid) return i;
        }
        return _layout.Count;
    }

    private double InsertionX(int index, VideoClip dragged)
    {
        if (_layout.Count == 0) return X0;
        if (index >= _layout.Count) return TimeToX(_layout[^1].End);
        return TimeToX(_layout[index].Start);
    }

    // ---------------- moving voice clips ----------------

    /// <summary>Timeline start, length and source start of what is moved: the whole clip if it is placed freely, else the audible part.</summary>
    private static (double Start, double Length, double SrcIn) VoiceMoveRange(VoiceSegment seg) =>
        seg.Voice.IsSynced ? (seg.Start, seg.Duration, seg.SrcIn) : (seg.FullStart, seg.Voice.Out - seg.Voice.In, seg.Voice.In);

    /// <summary>The video clip a voice at this position belongs to: the one it overlaps most.</summary>
    private VideoClipLayout? VoiceDropTarget(double start, double length)
    {
        if (_layout.Count == 0) return null;
        VideoClipLayout? best = null;
        double bestOverlap = 0;
        foreach (var l in _layout)
        {
            double o = Math.Min(l.End, start + length) - Math.Max(l.Start, start);
            if (o > bestOverlap + 0.0005) { bestOverlap = o; best = l; }
        }
        return best ?? (start >= _layout[^1].End ? _layout[^1] : _layout[0]);
    }

    /// <summary>
    /// Links the dragged voice to the clip under its new position. Dropped onto its own recording at the right time it
    /// is in sync again; otherwise it is placed freely. A black clip grows if the voice would be cut at its end.
    /// </summary>
    private void DropVoice(VoiceSegment seg, double start, bool sync)
    {
        var v = seg.Voice;
        var (_, len, srcIn) = VoiceMoveRange(seg);
        var target = VoiceDropTarget(start, len);
        if (target == null) return;
        v.VideoClipId = target.Clip.Id;
        v.In = srcIn;
        v.Out = srcIn + len;
        if (sync && target.Clip.SourceId == v.SourceId)
        {
            v.Offset = null;
            return;
        }
        v.Offset = start - target.Start;
        double over = start + len - target.End;
        if (target.Clip.IsBlack && over > 0.01)
            target.Clip.Out = Math.Min(target.Clip.Out + over, VideoClip.MaxBlackDuration);
    }

    // ---------------- text / audio item editing ----------------

    private IEnumerable<(double Start, double End)> Neighbours(object item) => item switch
    {
        TextClip t => Project!.TextClips.Where(x => x != t).Select(x => (x.Start, x.End)),
        ZoomClip z => Project!.ZoomClips.Where(x => x != z).Select(x => (x.Start, x.End)), // zooms never overlap
        ShapeClip => [], // shapes may overlap each other (shown in sub-lanes)
        AudioClip a => Project!.AudioClips.Where(x => x != a).Select(x => (x.Start, x.End)),
        _ => [],
    };

    /// <summary>Free space around the original position of the item on its track.</summary>
    private (double Min, double Max) FreeRange(object item, double origStart, double origEnd)
    {
        double min = 0, max = double.MaxValue;
        foreach (var (s, e) in Neighbours(item))
        {
            if (e <= origStart + 0.0005) min = Math.Max(min, e);
            else if (s >= origEnd - 0.0005) max = Math.Min(max, s);
        }
        return (min, max);
    }

    private void MoveItem(double dt)
    {
        var item = _dragItem!;
        double dur = _origDuration;
        var (min, max) = FreeRange(item, _origStart, _origStart + dur);
        double start = _origStart + dt;

        // snap either edge
        double snapStart = Snap(start, item);
        double snapEnd = Snap(start + dur, item) - dur;
        double best = start;
        if (Math.Abs(snapStart - start) > 1e-9 && Math.Abs(snapStart - start) <= Math.Abs(snapEnd - start) + 1e-9) best = snapStart;
        else if (Math.Abs(snapEnd - start) > 1e-9) best = snapEnd;
        if (best == start) _snapTime = null;
        else _snapTime = Math.Abs(best - snapStart) < 1e-9 ? snapStart : snapEnd + dur;

        start = Math.Clamp(best, min, Math.Max(min, max - dur));
        switch (item)
        {
            case TextClip t: t.Start = start; break;
            case ShapeClip sh: sh.Start = start; break;
            case AudioClip a: a.Start = start; break;
            case ZoomClip z: z.Start = start; break;
        }
    }

    private void TrimItemLeft(double dt)
    {
        var item = _dragItem!;
        double origEnd = _origStart + _origDuration;
        var (min, _) = FreeRange(item, _origStart, origEnd);
        if (item is AudioClip) min = Math.Max(min, _origStart - _origIn); // can't go before the file start
        double start = Math.Clamp(Snap(_origStart + dt, item), min, origEnd - TimelineMath.MinClipLength);
        switch (item)
        {
            case TextClip t:
                t.Start = start; t.Duration = origEnd - start;
                break;
            case ShapeClip sh:
                sh.Start = start; sh.Duration = origEnd - start;
                break;
            case ZoomClip z:
                z.Start = start; z.Duration = origEnd - start;
                break;
            case AudioClip a:
                a.In = _origIn + (start - _origStart);
                a.Start = start; a.Duration = origEnd - start;
                break;
        }
    }

    private void TrimItemRight(double dt)
    {
        var item = _dragItem!;
        var (_, max) = FreeRange(item, _origStart, _origStart + _origDuration);
        if (item is AudioClip a0 && a0.SourceDuration > 0) max = Math.Min(max, _origStart + (a0.SourceDuration - a0.In));
        double end = Math.Clamp(Snap(_origStart + _origDuration + dt, item), _origStart + TimelineMath.MinClipLength, max);
        switch (item)
        {
            case TextClip t: t.Duration = end - t.Start; break;
            case ShapeClip sh: sh.Duration = end - sh.Start; break;
            case AudioClip a: a.Duration = end - a.Start; break;
            case ZoomClip z: z.Duration = end - z.Start; break;
        }
    }

    /// <summary>Snaps a time to the playhead, 0, the video end and the edges of all other clips.</summary>
    private double Snap(double t, object? exclude)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) || Project == null) return t; // Alt = no snapping
        double threshold = SnapPixels / Pps;
        var candidates = new List<double> { 0, Playhead };
        foreach (var l in _layout) if (l.Clip != exclude) { candidates.Add(l.Start); candidates.Add(l.End); }
        foreach (var x in Project.TextClips) if (x != exclude) { candidates.Add(x.Start); candidates.Add(x.End); }
        foreach (var x in Project.ShapeClips) if (x != exclude) { candidates.Add(x.Start); candidates.Add(x.End); }
        foreach (var x in Project.AudioClips) if (x != exclude) { candidates.Add(x.Start); candidates.Add(x.End); }
        foreach (var x in Project.ZoomClips) if (x != exclude) { candidates.Add(x.Start); candidates.Add(x.End); }
        foreach (var x in Project.Markers) if (x != exclude) candidates.Add(x.Time);
        foreach (var x in _voiceSegments) if (x.Voice != exclude) { candidates.Add(x.Start); candidates.Add(x.End); }
        double best = t, dist = threshold;
        foreach (var c in candidates)
        {
            double d = Math.Abs(c - t);
            if (d < dist) { dist = d; best = c; }
        }
        if (best != t) _snapTime = best;
        return best;
    }

    private void UpdateHoverCursor(Point p)
    {
        var hoverPoint = TrackAt(p.Y) == TimelineTrack.Audio ? HitAutoPoint(p) : null;
        if (hoverPoint != _hoverPoint) { _hoverPoint = hoverPoint; InvalidateVisual(); }
        if (hoverPoint != null) { Cursor = Cursors.SizeAll; return; }
        if (TrackAt(p.Y) == TimelineTrack.Audio && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Cursor = Cursors.Cross; return; }
        var hit = HitTestAt(p);
        int marker = hit.Part == Part.Transition ? hit.Index : -1;
        if (marker != _hoverMarker) { _hoverMarker = marker; InvalidateVisual(); }
        Cursor = hit.Part switch
        {
            Part.LeftEdge or Part.RightEdge => Cursors.SizeWE,
            Part.Transition => Cursors.Hand,
            Part.Body => Cursors.Hand,
            _ => hit.Track == TimelineTrack.Ruler ? Cursors.IBeam : null,
        };
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverMarker != -1) { _hoverMarker = -1; InvalidateVisual(); }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_scroll == null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // zoom around the mouse position
            var p = e.GetPosition(this);
            double t = XToTime(p.X);
            double screenX = p.X - _scroll.HorizontalOffset;
            PixelsPerSecond = Math.Clamp(Pps * Math.Pow(1.18, e.Delta / 120.0), MinPps, MaxPps);
            UpdateLayout();
            _scroll.ScrollToHorizontalOffset(Math.Max(0, TimeToX(t) - screenX));
        }
        else
        {
            _scroll.ScrollToHorizontalOffset(Math.Max(0, _scroll.HorizontalOffset - e.Delta));
        }
        e.Handled = true;
    }

    // ---------------- context menus ----------------

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var p = e.GetPosition(this);
        var hit = HitTestAt(p);
        double time = XToTime(p.X);
        var menu = new ContextMenu { PlacementTarget = this };

        MenuItem Item(string header, string glyph, string gesture, Action action, bool enabled = true)
        {
            var mi = new MenuItem
            {
                Header = header,
                InputGestureText = gesture,
                IsEnabled = enabled,
                Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 },
            };
            mi.Click += (_, _) => action();
            return mi;
        }

        if (hit.Item != null) SelectedItem = hit.Item;

        switch (hit.Item)
        {
            case VideoClip v:
                menu.Items.Add(Item(L.T("Split at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                if (Project?.VideoClips.IndexOf(v) > 0)
                {
                    var trans = new MenuItem { Header = L.T("Transition In"), Icon = new TextBlock { Text = "\uE8AB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
                    foreach (var ti in TransitionCatalog.All)
                    {
                        var kind = ti.Kind;
                        var mi = new MenuItem { Header = ti.DisplayName, IsCheckable = true, IsChecked = v.Transition == kind };
                        mi.Click += (_, _) => Host?.SetTransition(v, kind);
                        trans.Items.Add(mi);
                    }
                    menu.Items.Add(trans);
                }
                int vi = Project?.VideoClips.IndexOf(v) ?? -1;
                menu.Items.Add(Item(L.T("Insert Black Clip Before"), "\uE71A", "", () => Host?.InsertBlackClip(vi, 2)));
                menu.Items.Add(Item(L.T("Insert Black Clip After"), "\uE71A", "", () => Host?.InsertBlackClip(vi + 1, 2)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(v.IsBlack ? L.T("Delete Black Clip") : L.T("Delete Clip"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case ChapterMarker cm:
                menu.Items.Add(Item(L.T("Rename Chapter…"), "\uE8AC", "", () => Host?.RenameMarker(cm)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete Chapter Marker"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case ZoomClip:
                menu.Items.Add(Item(L.T("Duplicate"), "\uE8C8", L.Keys("Ctrl+D"), () => Host?.DuplicateSelected()));
                menu.Items.Add(Item(L.T("Auto Zoom from Clicks"), "\uE71E", "", () => Host?.AutoZoom()));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete Zoom"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case TextClip:
                menu.Items.Add(Item(L.T("Duplicate"), "\uE8C8", L.Keys("Ctrl+D"), () => Host?.DuplicateSelected()));
                menu.Items.Add(Item(L.T("Split at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete Text Box"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case ShapeClip:
                menu.Items.Add(Item(L.T("Duplicate"), "\uE8C8", L.Keys("Ctrl+D"), () => Host?.DuplicateSelected()));
                menu.Items.Add(Item(L.T("Split at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete Shape"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case CameraClip cam:
                menu.Items.Add(Item(cam.Hidden ? L.T("Show Camera Here") : L.T("Hide Camera Here"), cam.Hidden ? "\uE7B3" : "\uED1A", "H",
                    () => cam.Hidden = !cam.Hidden));
                menu.Items.Add(Item(L.T("Split Camera at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                menu.Items.Add(Item(L.T("Apply Position & Look to All Camera Clips"), "\uE8B3", "", () => Host?.ApplyCameraToAll(cam)));
                if (Project is { } cp)
                    menu.Items.Add(Item(cp.CameraMuted ? L.T("Unmute Camera Track") : L.T("Mute Camera Track"), cp.CameraMuted ? "\uE714" : "\uE74F", "",
                        () => cp.CameraMuted = !cp.CameraMuted));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete This Camera Part"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case VoiceClip:
                menu.Items.Add(Item(L.T("Split Voice at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete This Voice Part"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            case AudioClip:
                menu.Items.Add(Item(L.T("Split at Playhead"), "\uE8C6", "S", () => Host?.SplitAtPlayhead()));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item(L.T("Delete Music Clip"), "\uE74D", L.Keys("Del"), () => Host?.DeleteSelected()));
                break;
            default:
                if (hit.Track == TimelineTrack.Text) menu.Items.Add(Item(L.T("Add Text Box Here"), "\uE8D2", "", () => Host?.AddTextAt(time)));
                else if (hit.Track == TimelineTrack.Shape)
                {
                    var add = new MenuItem { Header = L.T("Draw Shape Here"), Icon = new TextBlock { Text = "\uE70F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 } };
                    foreach (var mi in ShapeMenu.Items(k => Host?.AddShapeAt(time, k))) add.Items.Add(mi);
                    menu.Items.Add(add);
                }
                else if (hit.Track == TimelineTrack.Audio) menu.Items.Add(Item(L.T("Add Music Here…"), "\uEC4F", "", () => Host?.AddMusicAt(time)));
                else if (hit.Track == TimelineTrack.Zoom)
                {
                    menu.Items.Add(Item(L.T("Add Zoom Here"), "\uE71E", "Z", () => Host?.AddZoomAt(time)));
                    menu.Items.Add(Item(L.T("Auto Zoom from Clicks"), "\uE71E", "", () => Host?.AutoZoom()));
                }
                else if (hit.Track == TimelineTrack.Ruler) menu.Items.Add(Item(L.T("Add Chapter Marker Here"), "\uE7C1", "C", () => Host?.AddMarkerAt(time)));
                else if (hit.Track == TimelineTrack.Camera && Project is { CameraClips.Count: > 0 } cmp)
                    menu.Items.Add(Item(cmp.CameraMuted ? L.T("Unmute Camera Track") : L.T("Mute Camera Track"), cmp.CameraMuted ? "\uE714" : "\uE74F", "",
                        () => cmp.CameraMuted = !cmp.CameraMuted));
                else if (hit.Track == TimelineTrack.Video && Project is { VideoClips.Count: > 0 } vp)
                    menu.Items.Add(Item(L.T("Add Black Clip at End"), "\uE71A", "", () => Host?.InsertBlackClip(vp.VideoClips.Count, 2)));
                else return;
                break;
        }
        if (hit.Track == TimelineTrack.Audio && Project is { } proj)
        {
            menu.Items.Add(new Separator());
            var point = HitAutoPoint(p);
            if (point != null)
                menu.Items.Add(Item(L.T("Delete Volume Point"), "\uE738", L.Keys("Double-click"), () => proj.MusicAutomation.Remove(point)));
            else
            {
                double level = SnapLevel(YToLevel(p.Y));
                menu.Items.Add(Item(L.F("Add Volume Point Here ({0:0} %)", level * 100), "\uE710", L.Keys("Ctrl+Click"), () => AddAutoPoint(time, level)));
            }
            if (proj.VoiceClips.Count > 0 && proj.AudioClips.Count > 0)
                menu.Items.Add(Item(L.T("Level Music to Voice"), "\uE9E9", "", () => Host?.AutoLevelMusic()));
            if (proj.MusicAutomation.Count > 0)
                menu.Items.Add(Item(L.T("Clear Volume Automation"), "\uE894", "", () => proj.MusicAutomation.Clear()));
        }
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void OpenTransitionMenu(VideoClip clip)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        menu.Items.Add(new MenuItem { Header = L.T("Transition into this clip"), IsEnabled = false });
        foreach (var ti in TransitionCatalog.All)
        {
            var kind = ti.Kind;
            var mi = new MenuItem { Header = ti.DisplayName, IsCheckable = true, IsChecked = clip.Transition == kind, ToolTip = ti.DisplayDescription };
            mi.Click += (_, _) => Host?.SetTransition(clip, kind);
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    // ---------------- drag & drop of files ----------------

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            var p = e.GetPosition(this);
            Host?.DropFiles(files, XToTime(p.X), TrackAt(p.Y));
        }
        e.Handled = true;
    }

    public static bool IsAudioFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".flac" or ".wma";
}
