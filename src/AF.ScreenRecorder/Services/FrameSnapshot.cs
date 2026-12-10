using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// "Screenshot" of the finished video at a point in time, in the original video size (project output size),
/// including the camera overlay, shapes, click effects and text boxes.
///
/// The video frame is taken from the source in full resolution and all annotations are drawn with the
/// same renderers as the export – so the result is identical to the exported frame, but available instantly.
/// Inside a transition FFmpeg computes exactly that one blended frame from the two clips involved.
/// </summary>
public static class FrameSnapshot
{
    public static async Task<BitmapSource> RenderAsync(Project p, double time, FrameGrabber grabber, CancellationToken ct = default)
    {
        int W = Math.Max(2, p.OutputWidth), H = Math.Max(2, p.OutputHeight);
        var layout = TimelineMath.Layout(p.VideoClips);
        double videoEnd = TimelineMath.VideoDuration(layout);
        if (videoEnd <= 0) throw new InvalidOperationException(L.T("There is no video at this position."));
        double t = Math.Clamp(time, 0, Math.Max(0, videoEnd - 0.001));

        // ---- 1) the video frame ----
        ImageSource? baseImage = null;
        Rect baseRect = new(0, 0, W, H);
        var transition = layout.FirstOrDefault(l => l.TransitionIn > 0 && t >= l.Start && t < l.Start + l.TransitionIn);
        if (transition != null)
        {
            baseImage = await TransitionFrameAsync(p, layout, transition, t - transition.Start, W, H, ct);
        }
        else if (TimelineMath.Locate(layout, t) is var (clip, srcTime) && clip?.Clip.IsBlack != true)
        {
            // (black clip: nothing to draw below the annotations)
            var src = clip != null ? p.FindSource(clip.Clip.SourceId) : null;
            if (src == null || !File.Exists(src.Path)) throw new FileNotFoundException(L.T("The source video of this clip is missing."));
            var frame = await grabber.GetFrameAsync(src.Path, srcTime, Math.Max(16, src.Width > 0 ? src.Width : W), ct);
            if (frame != null)
            {
                baseImage = frame;
                // same fit + centre (black bars) as the render pipeline
                double sw = frame.PixelWidth, sh = frame.PixelHeight;
                double s = Math.Min(W / sw, H / sh);
                baseRect = new Rect((W - sw * s) / 2, (H - sh * s) / 2, sw * s, sh * s);
            }
        }

        // ---- camera pictures (loaded before drawing: the drawing context must not span awaits) ----
        var cameras = new List<(CameraClip Camera, double Alpha, BitmapSource? Picture, BitmapSource? Mask)>();
        // inside a transition the camera overlays are already part of the blended frame (rendered by FFmpeg)
        foreach (var vc in CameraMath.Visible(p, layout).Where(v => transition == null && t >= v.Start && t < v.End))
        {
            var src = p.FindSource(vc.Camera.SourceId);
            BitmapSource? pic = null, mask = null;
            double camT = vc.Segment.CamIn + (t - vc.Start);
            if (src?.CameraPath != null && File.Exists(src.CameraPath))
                pic = await grabber.GetFrameAsync(src.CameraPath, camT, Math.Max(16, src.CameraWidth > 0 ? src.CameraWidth : 1280), ct);
            if (vc.Camera.UsesMask && src is { HasCameraMask: true })
                mask = await grabber.GetFrameAsync(src.CameraMaskPath!, camT, 1280, ct);
            cameras.Add((vc.Camera, vc.AlphaAt(t), pic, mask));
        }

        // ---- 2a) the picture: zoomed screen video + camera (what blur / pixelate work on) ----
        var zoom = transition == null ? ZoomMath.At(p, t) : ZoomState.None; // a transition frame is zoomed by FFmpeg
        var stage1 = new DrawingVisual();
        using (var dc = stage1.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, W, H));
            var colorClip = TimelineMath.Locate(layout, t).Clip;
            if (transition == null && colorClip is { Clip.IsBlack: true })
                dc.DrawRectangle(new SolidColorBrush(TextBoxRenderer.ParseColor(colorClip.Clip.Color, Colors.Black)), null, new Rect(0, 0, W, H));
            if (baseImage != null)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, H)));
                dc.PushTransform(new MatrixTransform(zoom.Matrix));
                dc.DrawImage(baseImage, baseRect);
                dc.Pop();
                dc.Pop();
            }
            foreach (var (cam, alpha, pic, mask) in cameras) CameraOverlayRenderer.Draw(dc, cam, pic, alpha, mask);
        }
        var picture = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        picture.Render(stage1);
        picture.Freeze();

        // ---- 2b) compose: picture → blur/pixelate → shapes → cursor → click effects → keys → text boxes (export order) ----
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(picture, new Rect(0, 0, W, H));
            foreach (var sh in p.ShapeClips.Where(x => x.IsCensor && t >= x.Start && t < x.End))
                CensorRenderer.Draw(dc, picture, new Rect(0, 0, W, H), new Rect(new Point(sh.X1, sh.Y1), new Point(sh.X2, sh.Y2)),
                    sh.Kind == ShapeKind.Pixelate, sh.CensorStrength, H);

            foreach (var sh in p.ShapeClips.Where(x => !x.IsCensor && t >= x.Start && t < x.End))
            {
                dc.PushOpacity(FadeAlpha(t, sh.Start, sh.Duration, sh.FadeIn, sh.FadeOut));
                ShapeRenderer.Draw(dc, sh, W, H);
                dc.Pop();
            }

            CursorRenderer.Draw(dc, p, t);

            double radius = ClickEffectRenderer.Radius(H, p.ClickEffectSize);
            foreach (var (click, progress) in ClickEffectRenderer.ActiveAt(p, t))
                ClickEffectRenderer.Draw(dc, click.Position, click.Kind, progress,
                    TextBoxRenderer.ParseColor(p.ClickColor(click.Kind), Colors.White), radius);

            foreach (var k in KeystrokeRenderer.PlaceAll(p).Where(k => t >= k.Start && t < k.End))
                KeystrokeRenderer.Draw(dc, p, k.Text, KeystrokeRenderer.Alpha(k, t));

            foreach (var tx in p.TextClips.Where(x => t >= x.Start && t < x.End))
            {
                dc.PushTransform(new TranslateTransform(tx.X, tx.Y));
                dc.PushOpacity(FadeAlpha(t, tx.Start, tx.Duration, tx.FadeIn, tx.FadeOut));
                TextBoxRenderer.Draw(dc, tx);
                dc.Pop();
                dc.Pop();
            }
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Opacity of an item with fade-in / fade-out at time t (same as the export's alpha fades).</summary>
    public static double FadeAlpha(double t, double start, double duration, double fadeIn, double fadeOut)
    {
        double local = t - start;
        double fi = Math.Min(fadeIn, duration / 2), fo = Math.Min(fadeOut, duration / 2);
        double a = 1;
        if (fi > 0.01 && local < fi) a = local / fi;
        if (fo > 0.01 && duration - local < fo) a = Math.Min(a, (duration - local) / fo);
        return Math.Clamp(a, 0, 1);
    }

    /// <summary>
    /// One frame inside a transition: both clips are normalised exactly like in the render pipeline,
    /// blended with the same xfade transition, and the frame at <paramref name="offset"/> is returned.
    /// </summary>
    private static async Task<BitmapSource> TransitionFrameAsync(Project p, IList<VideoClipLayout> layout, VideoClipLayout next,
        double offset, int W, int H, CancellationToken ct)
    {
        var prev = layout[next.Index - 1];
        double tr = next.TransitionIn;
        double aStart = prev.Clip.In + (next.Start - prev.Start); // where clip A is when the transition begins
        // camera overlays of both clips, exactly as in the export (each on its own clip, then blended)
        string work = Path.Combine(AppSettings.TempFolder, "snapshot_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        var camAssets = RenderService.CreateCameraAssets(p, layout, TimelineMath.VideoDuration(layout), 1, work)
                                     .Where(c => c.ClipIndex == prev.Index || c.ClipIndex == next.Index).ToList();
        string norm = $"setpts=PTS-STARTPTS,scale={W}:{H}:force_original_aspect_ratio=decrease," +
                      $"pad={W}:{H}:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1,fps={p.Fps}," +
                      $"tpad=stop_mode=clone:stop_duration=1,trim=duration={Ffmpeg.F(tr)},setpts=PTS-STARTPTS,format=yuv420p,settb=AVTB";
        string name = TransitionCatalog.Get(next.Clip.Transition).FfmpegName;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error" };
        args.AddRange(RenderService.ClipInputArgs(p, prev.Clip, aStart, tr + 0.5, W, H));
        args.AddRange(RenderService.ClipInputArgs(p, next.Clip, next.Clip.In, tr + 0.5, W, H));
        int input = 2;
        string zoom = ZoomMath.Filter(p, next.Start, tr, W, H, 1);
        var g = new System.Text.StringBuilder($"[0:v]{norm}{zoom}[a0];\n[1:v]{norm}{zoom}[b0];\n");
        // the window of both streams starts at the beginning of the transition on the timeline
        string la = "a0", lb = "b0";
        int k = 0;
        foreach (var cam in camAssets)
        {
            if (cam.ClipIndex == prev.Index) la = RenderService.AppendCameraOverlay(g, args, ref input, la, cam, next.Start, tr, p.Fps, $"ka{k++}");
            else lb = RenderService.AppendCameraOverlay(g, args, ref input, lb, cam, next.Start, tr, p.Fps, $"kb{k++}");
        }
        g.Append($"[{la}]format=yuv420p,settb=AVTB[a];\n[{lb}]format=yuv420p,settb=AVTB[b];\n");
        g.Append($"[a][b]xfade=transition={name}:duration={Ffmpeg.F(tr)}:offset=0," +
                 $"trim=start={Ffmpeg.F(Math.Clamp(offset, 0, tr - 0.001))},setpts=PTS-STARTPTS,format=rgb24[v]");
        string script = Path.Combine(work, "graph.txt");
        await File.WriteAllTextAsync(script, g.ToString(), ct);
        args.AddRange(Ffmpeg.FilterScriptArgs(script));
        args.AddRange(["-map", "[v]", "-frames:v", "1", "-f", "image2pipe", "-vcodec", "png", "-"]);
        byte[] bytes;
        try { bytes = await Ffmpeg.RunForBytesAsync(args, ct); }
        finally { try { Directory.Delete(work, true); } catch { /* still in use */ } }
        if (bytes.Length == 0) throw new InvalidOperationException(L.T("The transition frame could not be rendered."));
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static void SavePng(BitmapSource image, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
