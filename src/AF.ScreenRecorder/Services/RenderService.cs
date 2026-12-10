using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

public sealed class RenderSettings
{
    public required string OutputPath { get; init; }
    /// <summary>Output width/height; 0 = project size.</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    public string Preset { get; init; } = "medium";
    public int Crf { get; init; } = 20;
    public int AudioBitrateK { get; init; } = 192;
    /// <summary>Keyframe distance in frames (0 = encoder default). Short GOPs make seeking in the preview player reliable.</summary>
    public int KeyframeInterval { get; init; }
    /// <summary>Leave the voice track out (the live preview of the voice settings plays it separately).</summary>
    public bool ExcludeVoice { get; init; }
}

/// <summary>
/// Turns the project into one FFmpeg command: every clip is an input (fast input seeking),
/// clips are chained with xfade (transitions) or concat (hard cuts), text boxes are pre-rendered
/// PNGs overlaid with alpha fades, and all music clips are mixed with amix.
/// </summary>
public static class RenderService
{
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string F4(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    public static async Task RenderAsync(Project project, RenderSettings options, IProgress<double>? progress, CancellationToken ct)
    {
        var work = Directory.CreateDirectory(Path.Combine(AppSettings.TempFolder, "render_" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            double total = TimelineMath.OutputDuration(project);
            if (total <= 0) throw new InvalidOperationException(L.T("The timeline is empty – there is nothing to render."));

            // 1) text boxes → PNG (must run on the UI thread because WPF renders them)
            var visibleTexts = project.TextClips.Where(t => t.Start < total && t.Duration > 0).OrderBy(t => t.Start).ToList();
            var pngs = new List<string>();
            for (int i = 0; i < visibleTexts.Count; i++)
            {
                var png = Path.Combine(work, $"text_{i:000}.png");
                TextBoxRenderer.RenderToPng(visibleTexts[i], png);
                pngs.Add(png);
            }

            // 2) shapes → cropped PNGs, rendered directly at the export resolution (crisp lines)
            var shapeAssets = new List<ShapeAsset>();
            double outScale = OutputScale(project, options);
            int si = 0;
            // project order = stacking order (later shapes on top), exactly like the preview
            var censors = new List<CensorAsset>();
            foreach (var sh in project.ShapeClips.Where(x => x.Start < total && x.Duration > 0))
            {
                if (sh.IsCensor)
                {
                    // blur / pixelate: computed by FFmpeg from the video below
                    var b = new Rect(new Point(sh.X1, sh.Y1), new Point(sh.X2, sh.Y2));
                    int cx = Math.Max(0, (int)Math.Floor(b.X * outScale)), cy = Math.Max(0, (int)Math.Floor(b.Y * outScale));
                    int cw = Math.Min((int)Math.Ceiling(b.Width * outScale), Even((int)Math.Round(project.OutputWidth * outScale)) - cx);
                    int chh = Math.Min((int)Math.Ceiling(b.Height * outScale), Even((int)Math.Round(project.OutputHeight * outScale)) - cy);
                    if (cw >= 4 && chh >= 4)
                        censors.Add(new CensorAsset(cx, cy, cw, chh, sh.Start, Math.Min(sh.End, total), sh.Kind == ShapeKind.Pixelate,
                            CensorRenderer.BlockSize(sh.CensorStrength, project.OutputHeight) * outScale));
                    continue;
                }
                var png = Path.Combine(work, $"shape_{si++:000}.png");
                var pos = ShapeRenderer.RenderToPng(sh, project.OutputWidth, project.OutputHeight, outScale, png);
                shapeAssets.Add(new ShapeAsset(png, pos.X, pos.Y, sh.Start, Math.Min(sh.End, total), sh.FadeIn, sh.FadeOut));
            }

            // 2b) camera overlays → alpha mask / border PNGs at the export size (FFmpeg crops and scales the camera video)
            var cameraAssets = CreateCameraAssets(project, TimelineMath.Layout(project.VideoClips), total, outScale, work);

            // 3) click effects → one short PNG animation per click kind (also UI thread)
            ClickAssets? clicks = null;
            var placed = ClickEffectRenderer.PlaceAll(project).Where(c => c.Time < total).Take(MaxClickEffects).ToList();
            if (placed.Count > 0)
            {
                int outH = options.Height > 0 ? options.Height : project.OutputHeight;
                double radius = ClickEffectRenderer.Radius(outH, project.ClickEffectSize);
                var patterns = new Dictionary<ClickKind, string>();
                foreach (var kind in placed.Select(c => c.Kind).Distinct())
                {
                    var color = TextBoxRenderer.ParseColor(project.ClickColor(kind), Colors.White);
                    patterns[kind] = ClickEffectRenderer.RenderSequence(work, kind, color, radius, project.Fps);
                }
                clicks = new ClickAssets(placed, patterns, ClickEffectRenderer.CanvasSize(radius));
            }

            // 3b) keyboard shortcuts → one PNG per different text
            var keyAssets = new List<KeyAsset>();
            var keyPngs = new Dictionary<string, (string Png, Point Pos)>();
            foreach (var k in KeystrokeRenderer.PlaceAll(project).Where(k => k.Start < total).Take(MaxKeyOverlays))
            {
                if (!keyPngs.TryGetValue(k.Text, out var kp))
                {
                    var file = Path.Combine(work, $"key_{keyPngs.Count:000}.png");
                    kp = (file, KeystrokeRenderer.RenderToPng(project, k.Text, outScale, file));
                    keyPngs[k.Text] = kp;
                }
                keyAssets.Add(new KeyAsset(kp.Png, kp.Pos.X, kp.Pos.Y, k.Start, Math.Min(k.End, total)));
            }

            // 3c) separately recorded cursor → shape PNGs + per-frame movement commands
            var cursor = CursorRenderer.BuildExport(project, total, project.Fps, outScale, work);

            // 3d) chapters → FFmpeg metadata file
            string? chapters = null;
            if (project.Markers.Count > 0)
            {
                chapters = Path.Combine(work, "chapters.txt");
                File.WriteAllText(chapters, ChapterMath.FfMetadata(project, total), new UTF8Encoding(false));
            }

            // 4) command + filter script
            var script = Path.Combine(work, "graph.txt");
            var extras = new RenderExtras(censors, keyAssets, cursor, chapters);
            var args = BuildArguments(project, options, visibleTexts, pngs, script, total, clicks, shapeAssets, cameraAssets, extras);

            // 5) run (in the work folder: the cursor command file is referenced without a path)
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.OutputPath))!);
            await Ffmpeg.RunAsync(args, s => progress?.Report(Math.Clamp(s / total, 0, 1)), ct, work);
            progress?.Report(1);
        }
        catch
        {
            try { if (File.Exists(options.OutputPath)) File.Delete(options.OutputPath); } catch { /* locked */ }
            throw;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* temp file in use */ }
        }
    }

    /// <summary>More effects would mean hundreds of FFmpeg inputs; very long recordings keep the first ones.</summary>
    public const int MaxClickEffects = 400;
    public const int MaxKeyOverlays = 300;

    /// <summary>A blurred / pixelated area in export pixels; Block = blur radius or pixel size.</summary>
    public sealed record CensorAsset(int X, int Y, int W, int H, double Start, double End, bool Pixelate, double Block);
    /// <summary>A pre-rendered keyboard shortcut and where / when it is shown.</summary>
    public sealed record KeyAsset(string Png, double X, double Y, double Start, double End);
    /// <summary>The tutorial additions of an export.</summary>
    public sealed record RenderExtras(IList<CensorAsset> Censors, IList<KeyAsset> Keys, CursorRenderer.ExportAssets? Cursor, string? ChaptersFile);

    /// <summary>Pre-rendered click animations and where to place them (output time / project pixels).</summary>
    public sealed record ClickAssets(IReadOnlyList<ClickEffectRenderer.PlacedClick> Clicks, IReadOnlyDictionary<ClickKind, string> Patterns, int Size);

    /// <summary>
    /// One camera overlay segment in export pixels: the camera file from <paramref name="CamIn"/>, shown from Start to End,
    /// cropped to the fractions CropX … CropH of the camera picture, scaled to W × H, optionally mirrored, masked and framed.
    /// </summary>
    public sealed record CameraAsset(string CamPath, double CamIn, double Start, double End, int X, int Y, int W, int H,
        double CropX, double CropY, double CropW, double CropH, bool Mirror, string? MaskPng, string? BorderPng, double FadeIn, double FadeOut,
        int ClipIndex)
    {
        /// <summary>AI person mask of the camera (grayscale video) – used for a blurred, coloured or removed background.</summary>
        public string? PersonMask { get; init; }
        public CameraBackground Background { get; init; }
        public string BackgroundColor { get; init; } = "#FF000000";
        public double BackgroundBlur { get; init; } = 6;
    }

    /// <summary>
    /// The visible camera segments as export assets (mask / border PNGs rendered into <paramref name="work"/>, UI thread).
    /// Each asset belongs to one video clip (<see cref="CameraAsset.ClipIndex"/>): the overlay is put onto that clip's
    /// picture BEFORE the clips are joined, so transitions blend / wipe the camera together with the screen.
    /// </summary>
    public static List<CameraAsset> CreateCameraAssets(Project project, IList<VideoClipLayout> layout, double total, double outScale, string work)
    {
        var assets = new List<CameraAsset>();
        int ki = 0;
        foreach (var vc in CameraMath.Visible(project, layout))
        {
            var seg = vc.Segment;
            var c = seg.Camera;
            var src = project.FindSource(c.SourceId);
            if (src?.CameraPath == null || !File.Exists(src.CameraPath) || seg.Start >= total) continue;
            double end = Math.Min(seg.End, total);
            if (end - seg.Start < 0.02) continue;
            int w = Math.Max(4, (int)Math.Round(c.Width * outScale)), h = Math.Max(4, (int)Math.Round(c.Height * outScale));
            string? mask = null, border = null;
            string id = Guid.NewGuid().ToString("N")[..8];
            if (c.Shape != CameraShape.Rectangle)
            {
                mask = Path.Combine(work, $"cam_mask_{ki:000}_{id}.png");
                CameraOverlayRenderer.RenderMaskPng(w, h, c.Shape, mask);
            }
            if (c.BorderWidth * outScale >= 0.5)
            {
                border = Path.Combine(work, $"cam_border_{ki:000}_{id}.png");
                CameraOverlayRenderer.RenderBorderPng(w, h, c.Shape, c.BorderWidth * outScale, c.BorderColor, border);
            }
            var crop = CameraOverlayRenderer.CropFraction(src.CameraAspect, c.FrameAspect, c.Zoom);
            bool useMask = c.UsesMask && src.HasCameraMask;
            if (useMask && c.Background == CameraBackground.Remove) { mask = null; border = null; } // only the person is shown
            assets.Add(new CameraAsset(src.CameraPath, seg.CamIn, seg.Start, end,
                (int)Math.Round(c.X * outScale), (int)Math.Round(c.Y * outScale), w, h,
                crop.X, crop.Y, crop.Width, crop.Height, c.Mirror, mask, border,
                Math.Min(vc.FadeIn, (end - seg.Start) / 2), seg.End > total ? 0 : vc.FadeOut, seg.Clip.Index)
            {
                PersonMask = useMask ? src.CameraMaskPath : null,
                Background = useMask ? c.Background : CameraBackground.Original,
                BackgroundColor = c.BackgroundColor,
                BackgroundBlur = c.BackgroundBlur,
            });
            ki++;
        }
        return assets;
    }

    /// <summary>
    /// Puts one camera overlay onto the stream <paramref name="main"/>, whose time 0 is timeline time
    /// <paramref name="windowStart"/> and which lasts <paramref name="windowDuration"/> seconds. Returns the new label
    /// (or <paramref name="main"/> if the camera is not visible in that window).
    /// </summary>
    public static string AppendCameraOverlay(StringBuilder g, List<string> args, ref int input, string main, CameraAsset c,
        double windowStart, double windowDuration, int fps, string tag)
    {
        double from = Math.Max(c.Start, windowStart), to = Math.Min(c.End, windowStart + windowDuration);
        double dur = to - from;
        if (dur < 0.02) return main;
        double skip = from - c.Start;           // part of the camera segment before the window
        double local = from - windowStart;      // where it starts inside the window
        string r = fps.ToString(CultureInfo.InvariantCulture);
        args.AddRange(["-ss", F(c.CamIn + skip), "-t", F(dur + 0.5), "-i", c.CamPath]);
        int camInput = input++;
        g.Append($"[{camInput}:v]setpts=PTS-STARTPTS,fps={r},tpad=stop_mode=clone:stop_duration=2,trim=duration={F(dur)},setpts=PTS-STARTPTS,")
         .Append($"crop=w=iw*{F4(c.CropW)}:h=ih*{F4(c.CropH)}:x=iw*{F4(c.CropX)}:y=ih*{F4(c.CropY)},scale={c.W}:{c.H},setsar=1,");
        if (c.Mirror) g.Append("hflip,");
        g.Append($"format=rgba[{tag}r];\n");
        string camLabel = $"{tag}r";
        // AI background: the person mask has the same timing and framing as the camera file
        if (c.PersonMask != null && c.Background != CameraBackground.Original)
        {
            args.AddRange(["-ss", F(c.CamIn + skip), "-t", F(dur + 0.5), "-i", c.PersonMask]);
            int maskInput = input++;
            g.Append($"[{maskInput}:v]setpts=PTS-STARTPTS,fps={r},tpad=stop_mode=clone:stop_duration=2,trim=duration={F(dur)},setpts=PTS-STARTPTS,")
             .Append($"crop=w=iw*{F4(c.CropW)}:h=ih*{F4(c.CropH)}:x=iw*{F4(c.CropX)}:y=ih*{F4(c.CropY)},scale={c.W}:{c.H}:flags=bilinear,");
            if (c.Mirror) g.Append("hflip,");
            g.Append($"format=gray[{tag}q];\n");
            switch (c.Background)
            {
                case CameraBackground.Blur:
                {
                    int rad = Math.Clamp((int)Math.Round(Math.Min(c.W, c.H) * 0.012 * c.BackgroundBlur), 1, Math.Max(1, Math.Min(c.W, c.H) / 2 - 1));
                    g.Append($"[{camLabel}]split=2[{tag}r1][{tag}r2];\n[{tag}r2]boxblur=lr={rad}:lp=2[{tag}rb];\n")
                     .Append($"[{tag}r1][{tag}q]alphamerge[{tag}p];\n[{tag}rb][{tag}p]overlay=0:0:format=auto,format=rgba[{tag}g];\n");
                    break;
                }
                case CameraBackground.Color:
                    g.Append($"color=c={FfColor(c.BackgroundColor)}:s={c.W}x{c.H}:r={r}:d={F(dur + 0.5)},format=rgba[{tag}bg];\n")
                     .Append($"[{camLabel}][{tag}q]alphamerge[{tag}p];\n[{tag}bg][{tag}p]overlay=0:0:format=auto:shortest=1,format=rgba[{tag}g];\n");
                    break;
                default: // Remove: only the person, the screen shows through
                    g.Append($"[{camLabel}][{tag}q]alphamerge[{tag}g];\n");
                    break;
            }
            camLabel = $"{tag}g";
        }
        if (c.MaskPng != null)
        {
            args.AddRange(["-loop", "1", "-framerate", r, "-t", F(dur), "-i", c.MaskPng]);
            g.Append($"[{input}:v]format=gray,scale={c.W}:{c.H}[{tag}m];\n[{camLabel}][{tag}m]alphamerge[{tag}a];\n");
            camLabel = $"{tag}a";
            input++;
        }
        if (c.BorderPng != null)
        {
            args.AddRange(["-loop", "1", "-framerate", r, "-t", F(dur), "-i", c.BorderPng]);
            g.Append($"[{camLabel}][{input}:v]overlay=0:0:shortest=1:format=auto[{tag}b];\n");
            camLabel = $"{tag}b";
            input++;
        }
        g.Append($"[{camLabel}]format=rgba");
        // fades only where the overlay really appears / disappears inside this window
        if (c.FadeIn > 0.01 && skip < 0.001) g.Append($",fade=t=in:st=0:d={F(c.FadeIn)}:alpha=1");
        if (c.FadeOut > 0.01 && to >= c.End - 0.001) g.Append($",fade=t=out:st={F(Math.Max(0, dur - c.FadeOut))}:d={F(c.FadeOut)}:alpha=1");
        g.Append($",setpts=PTS+{F(local)}/TB[{tag}f];\n");
        string outLabel = $"{tag}o";
        g.Append($"[{main}][{tag}f]overlay=x={c.X}:y={c.Y}:eof_action=pass:enable='between(t,{F(local)},{F(local + dur)})'[{outLabel}];\n");
        return outLabel;
    }

    /// <summary>A pre-rendered shape: PNG plus its position in export pixels and its display time.</summary>
    public sealed record ShapeAsset(string Png, double X, double Y, double Start, double End, double FadeIn, double FadeOut);

    /// <summary>
    /// FFmpeg input arguments for a part of a video clip. Black clips are generated (lavfi colour source),
    /// so they need no file and pass through exactly the same normalisation chain as recordings.
    /// </summary>
    public static string[] ClipInputArgs(Project project, VideoClip clip, double from, double duration, int width, int height)
    {
        if (clip.IsBlack)
            return ["-f", "lavfi", "-t", F(duration), "-i",
                    $"color=c={FfColor(clip.Color)}:s={Math.Max(2, width)}x{Math.Max(2, height)}:r={Math.Max(1, project.Fps)}"];
        var src = project.FindSource(clip.SourceId) ?? throw new InvalidOperationException(L.T("A clip references a missing source file."));
        if (!File.Exists(src.Path)) throw new FileNotFoundException(L.T("Source video not found: ") + src.Path);
        return ["-ss", F(from), "-t", F(duration), "-i", src.Path];
    }

    /// <summary>Export size / project size (1 = original resolution).</summary>
    public static double OutputScale(Project project, RenderSettings o)
    {
        int pw = Math.Max(2, project.OutputWidth);
        return Even(o.Width > 0 ? o.Width : pw) / (double)pw;
    }

    public static List<string> BuildArguments(Project project, RenderSettings o, IList<TextClip> texts, IList<string> pngs, string scriptPath, double total,
        ClickAssets? clicks = null, IList<ShapeAsset>? shapes = null, IList<CameraAsset>? cameras = null, RenderExtras? extras = null)
    {
        int pw = Math.Max(2, project.OutputWidth), ph = Math.Max(2, project.OutputHeight);
        int W = Even(o.Width > 0 ? o.Width : pw);
        int H = Even(o.Height > 0 ? o.Height : ph);
        double scale = OutputScale(project, o);
        int fps = project.Fps;

        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        var g = new StringBuilder();
        int input = 0;

        // ---------- video clips ----------
        var layout = TimelineMath.Layout(project.VideoClips);
        var clipInputs = new int[layout.Count];
        var clipSources = new MediaSource[layout.Count];
        for (int i = 0; i < layout.Count; i++)
        {
            var l = layout[i];
            clipInputs[i] = input;
            // black clips have no file: an empty source (no audio streams → silence in the clip sound chain)
            clipSources[i] = l.Clip.IsBlack ? new MediaSource { Width = W, Height = H }
                : project.FindSource(l.Clip.SourceId) ?? throw new InvalidOperationException(L.T("A clip references a missing source file."));
            args.AddRange(ClipInputArgs(project, l.Clip, l.Clip.In, l.Duration + 0.5, W, H));
            var clipCameras = cameras?.Where(cam => cam.ClipIndex == i).ToList() ?? new List<CameraAsset>();
            string clipLabel = clipCameras.Count == 0 ? $"c{i}" : $"cv{i}";
            g.Append($"[{input}:v]setpts=PTS-STARTPTS,scale={W}:{H}:force_original_aspect_ratio=decrease,")
             .Append($"pad={W}:{H}:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1,fps={fps},")
             .Append($"tpad=stop_mode=clone:stop_duration=1,trim=duration={F(l.Duration)},setpts=PTS-STARTPTS")
             // zoom track: smooth zoom into the screen video (camera, shapes and texts are not zoomed)
             .Append(ZoomMath.Filter(project, l.Start, l.Duration, W, H, scale))
             .Append($",format=yuv420p,settb=AVTB[{clipLabel}];\n");
            input++;
            // camera overlay of this clip (picture-in-picture) – on the clip itself, so transitions include it
            if (clipCameras.Count > 0)
            {
                for (int k = 0; k < clipCameras.Count; k++)
                    clipLabel = AppendCameraOverlay(g, args, ref input, clipLabel, clipCameras[k], l.Start, l.Duration, fps, $"k{i}_{k}");
                g.Append($"[{clipLabel}]format=yuv420p,settb=AVTB[c{i}];\n");
            }
        }

        string cur = "c0";
        for (int i = 1; i < layout.Count; i++)
        {
            var l = layout[i];
            string next = $"x{i}";
            if (l.TransitionIn > 0)
            {
                var name = TransitionCatalog.Get(l.Clip.Transition).FfmpegName;
                g.Append($"[{cur}][c{i}]xfade=transition={name}:duration={F(l.TransitionIn)}:offset={F(l.Start)}[{next}];\n");
            }
            else
            {
                g.Append($"[{cur}][c{i}]concat=n=2:v=1:a=0[{next}];\n");
            }
            cur = next;
        }

        // ---------- sound of the video clips (system audio / microphone / original) ----------
        // follows the cuts exactly: same trim, crossfade where the picture has a transition
        string? clipAudioOut = null;
        // (microphone streams on the separate voice track are mixed in further below)
        if (clipSources.Any(s => s.AudioStreams.Any(a => !a.SeparateTrack)))
        {
            for (int i = 0; i < layout.Count; i++)
            {
                var l = layout[i];
                var streams = clipSources[i].AudioStreams;
                var parts = new List<string>();
                for (int k = 0; k < streams.Count; k++)
                {
                    if (streams[k].SeparateTrack) continue;
                    double vol = streams[k].IsMicrophone ? l.Clip.MicVolume : l.Clip.Volume;
                    if (vol <= 0.001) continue;
                    string label = $"ca{i}_{k}";
                    g.Append($"[{clipInputs[i]}:a:{k}]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,volume={F(vol)}[{label}];\n");
                    parts.Add(label);
                }
                if (parts.Count == 0)
                    g.Append($"anullsrc=r=48000:cl=stereo,atrim=duration={F(l.Duration)}[ca{i}];\n");
                else
                {
                    if (parts.Count > 1)
                        g.Append(string.Concat(parts.Select(x => $"[{x}]"))).Append($"amix=inputs={parts.Count}:normalize=0:duration=longest,");
                    else
                        g.Append($"[{parts[0]}]");
                    g.Append($"apad,atrim=duration={F(l.Duration)},asetpts=PTS-STARTPTS[ca{i}];\n");
                }
            }
            string acur = "ca0";
            for (int i = 1; i < layout.Count; i++)
            {
                var l = layout[i];
                string next = $"cx{i}";
                if (l.TransitionIn > 0)
                    g.Append($"[{acur}][ca{i}]acrossfade=d={F(l.TransitionIn)}:c1=tri:c2=tri[{next}];\n");
                else
                    g.Append($"[{acur}][ca{i}]concat=n=2:v=0:a=1[{next}];\n");
                acur = next;
            }
            clipAudioOut = acur;
        }

        // ---------- blur / pixelate (hide sensitive data – below all annotations) ----------
        if (extras != null)
        {
            for (int k = 0; k < extras.Censors.Count; k++)
            {
                var c = extras.Censors[k];
                g.Append($"[{cur}]split=2[zm{k}][zs{k}];\n[zs{k}]crop=w={c.W}:h={c.H}:x={c.X}:y={c.Y},");
                if (c.Pixelate)
                {
                    int bw = Math.Max(1, (int)Math.Round(c.W / Math.Max(2, c.Block))), bh = Math.Max(1, (int)Math.Round(c.H / Math.Max(2, c.Block)));
                    g.Append($"scale=w={bw}:h={bh}:flags=area,scale=w={c.W}:h={c.H}:flags=neighbor");
                }
                else
                {
                    int r = Math.Clamp((int)Math.Round(c.Block), 1, Math.Max(1, Math.Min(c.W, c.H) / 2 - 1));
                    g.Append($"boxblur=lr={r}:lp=3:cr={Math.Max(1, r / 2)}:cp=3");
                }
                string next = $"vz{k}";
                g.Append($"[zb{k}];\n[zm{k}][zb{k}]overlay=x={c.X}:y={c.Y}:enable='between(t,{F(c.Start)},{F(c.End)})'[{next}];\n");
                cur = next;
            }
        }

        // ---------- shapes (directly on the video, below click effects and text boxes) ----------
        if (shapes != null)
        {
            for (int k = 0; k < shapes.Count; k++)
            {
                var sh = shapes[k];
                double dur = sh.End - sh.Start;
                if (dur <= 0) continue;
                args.AddRange(["-loop", "1", "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-t", F(total), "-i", sh.Png]);
                double fi = Math.Min(sh.FadeIn, dur / 2), fo = Math.Min(sh.FadeOut, dur / 2);
                g.Append($"[{input}:v]format=rgba");
                if (fi > 0.01) g.Append($",fade=t=in:st={F(sh.Start)}:d={F(fi)}:alpha=1");
                if (fo > 0.01) g.Append($",fade=t=out:st={F(sh.End - fo)}:d={F(fo)}:alpha=1");
                g.Append($"[s{k}];\n");
                string next = $"vs{k}";
                g.Append($"[{cur}][s{k}]overlay=x={F(sh.X)}:y={F(sh.Y)}:enable='between(t,{F(sh.Start)},{F(sh.End)})'[{next}];\n");
                cur = next;
                input++;
            }
        }

        // ---------- separately recorded cursor (moved frame by frame by sendcmd) ----------
        if (extras?.Cursor is { } cursorAssets)
        {
            g.Append($"[{cur}]sendcmd=f={Path.GetFileName(cursorAssets.CommandFile)}[vcm];\n");
            cur = "vcm";
            for (int k = 0; k < cursorAssets.Pngs.Count; k++)
            {
                args.AddRange(["-loop", "1", "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-t", F(total + 1), "-i", cursorAssets.Pngs[k]]);
                string next = $"vcu{k}";
                g.Append($"[{cur}][{input}:v]overlay@cur{k}=x=-4000:y=-4000:eof_action=pass[{next}];\n");
                cur = next;
                input++;
            }
        }

        // ---------- mouse click effects (below the text boxes) ----------
        if (clicks != null)
        {
            int n = 0;
            foreach (var c in clicks.Clicks)
            {
                if (!clicks.Patterns.TryGetValue(c.Kind, out var pattern)) continue;
                // the animation input starts exactly at the click time; after its last frame it simply disappears
                args.AddRange(["-itsoffset", F(c.Time), "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-i", pattern]);
                double x = Math.Round(c.Position.X * scale - clicks.Size / 2.0);
                double y = Math.Round(c.Position.Y * scale - clicks.Size / 2.0);
                string next = $"vc{n}";
                g.Append($"[{cur}][{input}:v]overlay=x={F(x)}:y={F(y)}:eof_action=pass[{next}];\n");
                cur = next;
                input++;
                n++;
            }
        }

        // ---------- keyboard shortcuts ----------
        if (extras != null)
        {
            for (int k = 0; k < extras.Keys.Count; k++)
            {
                var ka = extras.Keys[k];
                double dur = ka.End - ka.Start;
                if (dur < 0.05) continue;
                args.AddRange(["-loop", "1", "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-t", F(dur), "-i", ka.Png]);
                double fo = Math.Min(0.2, dur / 3);
                g.Append($"[{input}:v]format=rgba,fade=t=in:st=0:d={F(Math.Min(0.12, dur / 3))}:alpha=1,fade=t=out:st={F(dur - fo)}:d={F(fo)}:alpha=1,")
                 .Append($"setpts=PTS+{F(ka.Start)}/TB[kk{k}];\n");
                string next = $"vkk{k}";
                g.Append($"[{cur}][kk{k}]overlay=x={F(ka.X)}:y={F(ka.Y)}:eof_action=pass[{next}];\n");
                cur = next;
                input++;
            }
        }

        // ---------- text overlays ----------
        for (int k = 0; k < texts.Count; k++)
        {
            var t = texts[k];
            args.AddRange(["-loop", "1", "-framerate", fps.ToString(CultureInfo.InvariantCulture), "-t", F(total), "-i", pngs[k]]);
            double start = t.Start, end = Math.Min(t.End, total), dur = end - start;
            double fi = Math.Min(t.FadeIn, dur / 2), fo = Math.Min(t.FadeOut, dur / 2);
            g.Append($"[{input}:v]format=rgba");
            if (Math.Abs(scale - 1) > 0.0001) g.Append($",scale=iw*{F(scale)}:ih*{F(scale)}");
            if (fi > 0.01) g.Append($",fade=t=in:st={F(start)}:d={F(fi)}:alpha=1");
            if (fo > 0.01) g.Append($",fade=t=out:st={F(end - fo)}:d={F(fo)}:alpha=1");
            g.Append($"[t{k}];\n");
            string next = $"vt{k}";
            g.Append($"[{cur}][t{k}]overlay=x={F(Math.Round(t.X * scale))}:y={F(Math.Round(t.Y * scale))}:enable='between(t,{F(start)},{F(end)})'[{next}];\n");
            cur = next;
            input++;
        }
        string videoOut = cur;

        // ---------- music ----------
        var audioLabels = new List<string>();
        if (clipAudioOut != null) audioLabels.Add(clipAudioOut);

        // ---------- voice track: separate microphone recording, cut and placed exactly like its video clip ----------
        int vi = 0;
        foreach (var seg in o.ExcludeVoice ? new List<VoiceSegment>() : VoiceMath.Layout(project, layout))
        {
            var v = seg.Voice;
            var src = project.FindSource(v.SourceId);
            if (seg.Start >= total || src == null || !File.Exists(src.Path) || v.StreamIndex >= src.AudioStreams.Count || v.Volume <= 0.001) continue;
            double dur = Math.Min(seg.Duration, total - seg.Start);
            if (dur < 0.02) continue;
            double pre = VoicePreRoll(v, seg.SrcIn);
            args.AddRange(["-ss", F(seg.SrcIn - pre), "-t", F(dur + pre + 0.1), "-i", src.Path]);

            var (fi, fo) = VoiceFades(seg, layout);
            fi = Math.Min(fi, dur / 2);
            fo = Math.Min(fo, dur / 2);

            string label = $"vo{vi++}";
            AppendVoiceChain(g, $"{input}:a:{v.StreamIndex}", v, pre, dur, fi, fo, seg.Start, label);
            audioLabels.Add(label);
            input++;
        }
        var musicLabels = new List<string>();
        foreach (var a in project.AudioClips.Where(a => a.Start < total).OrderBy(a => a.Start))
        {
            var src = project.FindSource(a.SourceId);
            if (src == null || !File.Exists(src.Path)) continue;
            double dur = Math.Min(a.Duration, total - a.Start);
            args.AddRange(["-ss", F(a.In), "-t", F(dur), "-i", src.Path]);
            double fi = Math.Min(a.FadeIn, dur / 2), fo = Math.Min(a.FadeOut, dur / 2);
            int delayMs = (int)Math.Round(a.Start * 1000);
            string label = $"mu{musicLabels.Count}";
            g.Append($"[{input}:a]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,volume={F(a.Volume)}");
            if (fi > 0.01) g.Append($",afade=t=in:st=0:d={F(fi)}");
            if (fo > 0.01) g.Append($",afade=t=out:st={F(dur - fo)}:d={F(fo)}");
            if (delayMs > 0) g.Append($",adelay={delayMs}:all=1");
            g.Append($"[{label}];\n");
            musicLabels.Add(label);
            input++;
        }

        // music bus: all music clips mixed, then the track's volume automation (t = timeline time, the clips are
        // already placed with adelay) – drawn with the mouse on the music track
        var automation = VolumeAutomation.ToFfmpegExpression(project.MusicAutomation);
        if (automation != null && musicLabels.Count > 0)
        {
            string bus = musicLabels[0];
            if (musicLabels.Count > 1)
            {
                g.Append(string.Concat(musicLabels.Select(l => $"[{l}]")))
                 .Append($"amix=inputs={musicLabels.Count}:normalize=0:duration=longest[mbus];\n");
                bus = "mbus";
            }
            g.Append($"[{bus}]volume=eval=frame:volume='{automation}'[music];\n");
            audioLabels.Add("music");
        }
        else audioLabels.AddRange(musicLabels);

        string? audioOut = null;
        if (audioLabels.Count == 1) audioOut = audioLabels[0];
        else if (audioLabels.Count > 1)
        {
            g.Append(string.Concat(audioLabels.Select(l => $"[{l}]")))
             .Append($"amix=inputs={audioLabels.Count}:normalize=0:duration=longest[aout];\n");
            audioOut = "aout";
        }

        // the filter script must not end with a separator
        var graph = g.ToString().TrimEnd().TrimEnd(';');
        File.WriteAllText(scriptPath, graph, new UTF8Encoding(false));

        int chapterInput = -1;
        if (extras?.ChaptersFile != null)
        {
            args.AddRange(["-f", "ffmetadata", "-i", extras.ChaptersFile]);
            chapterInput = input++;
        }
        args.AddRange(Ffmpeg.FilterScriptArgs(scriptPath));
        args.AddRange(["-map", $"[{videoOut}]"]);
        if (chapterInput >= 0)
            args.AddRange(["-map_metadata", chapterInput.ToString(CultureInfo.InvariantCulture), "-map_chapters", chapterInput.ToString(CultureInfo.InvariantCulture)]);
        if (audioOut != null) args.AddRange(["-map", $"[{audioOut}]"]);
        args.AddRange(["-c:v", "libx264", "-preset", o.Preset, "-crf", o.Crf.ToString(CultureInfo.InvariantCulture),
                       "-pix_fmt", "yuv420p", "-r", fps.ToString(CultureInfo.InvariantCulture)]);
        if (o.KeyframeInterval > 0)
        {
            var k = o.KeyframeInterval.ToString(CultureInfo.InvariantCulture);
            // closed GOPs with an IDR frame every k frames: any seek position decodes cleanly
            args.AddRange(["-g", k, "-keyint_min", k, "-x264-params", "open-gop=0:scenecut=0"]);
        }
        if (audioOut != null) args.AddRange(["-c:a", "aac", "-b:a", $"{o.AudioBitrateK}k"]);
        args.AddRange(["-movflags", "+faststart", "-t", F(total), "-progress", "pipe:1", "-nostats", o.OutputPath]);
        return args;
    }

    private static int Even(int v) => Math.Max(2, v & ~1);

    /// <summary>"#AARRGGBB" → "0xRRGGBB" (FFmpeg colour syntax).</summary>
    public static string FfColor(string? hex)
    {
        var c = TextBoxRenderer.ParseColor(hex, Colors.Black);
        return $"0x{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    /// <summary>Fades of a voice part: its own, but where the picture has a transition the voice fades across it like the clip sound.</summary>
    public static (double In, double Out) VoiceFades(VoiceSegment seg, IList<VideoClipLayout> layout)
    {
        var v = seg.Voice;
        double fi = v.FadeIn, fo = v.FadeOut;
        if (seg.AtClipStart && seg.Clip.TransitionIn > 0) fi = Math.Max(fi, seg.Clip.TransitionIn);
        int ci = seg.Clip.Index;
        if (seg.AtClipEnd && ci + 1 < layout.Count && layout[ci + 1].TransitionIn > 0) fo = Math.Max(fo, layout[ci + 1].TransitionIn);
        return (fi, fo);
    }

    /// <summary>
    /// Seconds decoded before the audible part when the voice is processed: noise reduction, gate and compressor need a
    /// moment to settle, so they are already "warm" at the first audible sample (the pre-roll is trimmed away again).
    /// </summary>
    public static double VoicePreRoll(VoiceClip v, double srcFrom) => v.HasEnhancement ? Math.Clamp(srcFrom, 0, 1.0) : 0;

    /// <summary>
    /// The filter chain of one voice part: optional sound processing (mono), stereo, volume, pre-roll trim, length, fades and
    /// position on the timeline. Shared by the export and the live preview, so both sound identical.
    /// </summary>
    public static void AppendVoiceChain(StringBuilder g, string input, VoiceClip v, double pre, double dur, double fadeIn, double fadeOut,
        double timelineStart, string label, bool bypassEnhancement = false)
    {
        g.Append($"[{input}]");
        string fx = bypassEnhancement ? "" : v.Enhance?.ToFilter() ?? "";
        if (fx.Length > 0) g.Append("aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=mono,").Append(fx).Append(',');
        g.Append($"aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,volume={F(v.Volume)},");
        if (pre > 0.001) g.Append($"atrim=start={F(pre)},asetpts=PTS-STARTPTS,");
        g.Append($"atrim=duration={F(dur)},asetpts=PTS-STARTPTS");
        if (fadeIn > 0.005) g.Append($",afade=t=in:st=0:d={F(fadeIn)}");
        if (fadeOut > 0.005) g.Append($",afade=t=out:st={F(dur - fadeOut)}:d={F(fadeOut)}");
        int delayMs = (int)Math.Round(timelineStart * 1000);
        if (delayMs > 0) g.Append($",adelay={delayMs}:all=1");
        g.Append($"[{label}];\n");
    }
}
