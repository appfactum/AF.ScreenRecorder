using System.Diagnostics;
using System.IO;
using System.Net.Http;
using AF.ScreenRecorder.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// AI background separation for the camera recording ("Robust Video Matting", MobileNetV3, runs on the CPU).
/// The camera file is decoded with FFmpeg, every frame goes through the network and the alpha matte is written
/// as a lossless grayscale video ("&lt;camera&gt;.mask.mkv", white = person) that the preview and the export use.
/// Model: https://github.com/PeterL1n/RobustVideoMatting (GPL-3.0), downloaded once on first use (≈ 15 MB).
/// </summary>
public static class BackgroundMatting
{
    public const string ModelUrl = "https://github.com/PeterL1n/RobustVideoMatting/releases/download/v1.0.0/rvm_mobilenetv3_fp32.onnx";
    public const string ModelCredit = "Robust Video Matting (Lin, Yang, Saleemi, Sengupta – ByteDance / University of Washington), GPL-3.0";

    /// <summary>Frames per second of the mask (the export interpolates between them).</summary>
    public const int MaskFps = 15;
    /// <summary>Width of the analysed frames (height follows the camera aspect).</summary>
    public const int AnalyseWidth = 512;

    public static string ModelPath => Path.Combine(AppSettings.LocalFolder, "Models", "rvm_mobilenetv3_fp32.onnx");
    public static bool IsModelInstalled => File.Exists(ModelPath) && new FileInfo(ModelPath).Length > 1_000_000;

    public static string MaskPathFor(string cameraPath) => Path.ChangeExtension(cameraPath, null) + ".mask.mkv";

    /// <summary>Downloads the model if it is not there yet. Progress 0..1.</summary>
    public static async Task EnsureModelAsync(IProgress<(double Value, string Text)>? progress, CancellationToken ct)
    {
        if (IsModelInstalled) return;
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        string tmp = ModelPath + ".download";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AF.ScreenRecorder/1.0");
        using var response = await http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 15_000_000;
        await using (var src = await response.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmp))
        {
            var buffer = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                progress?.Report((Math.Min(1, done / (double)total), L.F("Downloading the AI model … {0:0.0} / {1:0.0} MB", done / 1048576.0, total / 1048576.0)));
            }
        }
        File.Move(tmp, ModelPath, true);
    }

    /// <summary>
    /// Analyses the camera file of <paramref name="source"/> and stores the mask path in <see cref="MediaSource.CameraMaskPath"/>.
    /// Progress 0..1 (model download, then frames).
    /// </summary>
    public static async Task<string> CreateMaskAsync(MediaSource source, IProgress<(double Value, string Text)>? progress, CancellationToken ct)
    {
        if (source.CameraPath is not { } camera || !File.Exists(camera))
            throw new FileNotFoundException(L.T("The camera recording of this clip was not found."), source.CameraPath);

        await EnsureModelAsync(progress, ct);
        progress?.Report((0, L.T("Loading the AI model …")));

        int camW = Math.Max(2, source.CameraWidth), camH = Math.Max(2, source.CameraHeight);
        int w = AnalyseWidth, h = Math.Max(16, (int)Math.Round(AnalyseWidth * camH / (double)camW / 2) * 2);
        double duration = Math.Max(0.1, source.CameraDuration);
        int expectedFrames = Math.Max(1, (int)Math.Ceiling(duration * MaskFps));
        string mask = MaskPathFor(camera);
        string tmp = mask + ".part.mkv";

        await Task.Run(() => Run(camera, tmp, w, h, expectedFrames, progress, ct), ct);

        File.Move(tmp, mask, true);
        source.CameraMaskPath = mask;
        return mask;
    }

    private static void Run(string camera, string output, int w, int h, int expectedFrames, IProgress<(double, string)>? progress, CancellationToken ct)
    {
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        options.IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2);
        using var session = new InferenceSession(ModelPath, options);

        // decoder: camera → rgb24 frames
        var decode = Ffmpeg.NewStartInfo([
            "-hide_banner", "-loglevel", "error", "-i", camera, "-an",
            "-vf", $"fps={MaskFps},scale={w}:{h}:flags=bilinear,format=rgb24",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1"]);
        // encoder: gray8 frames → lossless mask video
        var encode = Ffmpeg.NewStartInfo([
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "gray", "-s", $"{w}x{h}", "-r", MaskFps.ToString(), "-i", "pipe:0",
            "-c:v", "ffv1", "-pix_fmt", "gray", output]);

        using var dec = Process.Start(decode)!;
        using var enc = Process.Start(encode)!;
        var decErr = dec.StandardError.ReadToEndAsync();
        var encErr = enc.StandardError.ReadToEndAsync();
        _ = enc.StandardOutput.ReadToEndAsync();
        dec.StandardInput.Close();

        try
        {
            int pixels = w * h;
            var rgb = new byte[pixels * 3];
            var gray = new byte[pixels];
            var src = new DenseTensor<float>([1, 3, h, w]);
            var ratio = new DenseTensor<float>(new[] { DownsampleRatio(w, h) }, [1]);
            Tensor<float> r1 = Zero(), r2 = Zero(), r3 = Zero(), r4 = Zero();
            var input = dec.StandardOutput.BaseStream;
            var outStream = enc.StandardInput.BaseStream;
            var sw = Stopwatch.StartNew();
            int frame = 0;

            while (ReadExactly(input, rgb))
            {
                ct.ThrowIfCancellationRequested();
                var buf = src.Buffer.Span;
                for (int i = 0; i < pixels; i++)
                {
                    buf[i] = rgb[i * 3] / 255f;
                    buf[pixels + i] = rgb[i * 3 + 1] / 255f;
                    buf[2 * pixels + i] = rgb[i * 3 + 2] / 255f;
                }
                var inputs = new List<NamedOnnxValue>
                {
                    NamedOnnxValue.CreateFromTensor("src", src),
                    NamedOnnxValue.CreateFromTensor("r1i", r1),
                    NamedOnnxValue.CreateFromTensor("r2i", r2),
                    NamedOnnxValue.CreateFromTensor("r3i", r3),
                    NamedOnnxValue.CreateFromTensor("r4i", r4),
                    NamedOnnxValue.CreateFromTensor("downsample_ratio", ratio),
                };
                using (var results = session.Run(inputs))
                {
                    foreach (var r in results)
                    {
                        switch (r.Name)
                        {
                            case "pha":
                                var pha = r.AsTensor<float>();
                                int k = 0;
                                foreach (var a in pha) gray[k++] = (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255);
                                break;
                            // recurrent state: copy, the result collection is disposed after this frame
                            case "r1o": r1 = r.AsTensor<float>().Clone(); break;
                            case "r2o": r2 = r.AsTensor<float>().Clone(); break;
                            case "r3o": r3 = r.AsTensor<float>().Clone(); break;
                            case "r4o": r4 = r.AsTensor<float>().Clone(); break;
                        }
                    }
                }
                outStream.Write(gray);
                frame++;
                if (frame % 5 == 0)
                {
                    double done = Math.Min(1, frame / (double)expectedFrames);
                    double perFrame = sw.Elapsed.TotalSeconds / frame;
                    var left = TimeSpan.FromSeconds(Math.Max(0, (expectedFrames - frame) * perFrame));
                    progress?.Report((done, L.F("Separating the person from the background … {0:0} %  (about {1:m\\:ss} left)", done * 100, left)));
                }
            }
            outStream.Flush();
            enc.StandardInput.Close();
            dec.WaitForExit();
            enc.WaitForExit();
            if (frame == 0) throw new FfmpegException(L.T("The camera recording could not be decoded."), decErr.Result);
            if (enc.ExitCode != 0) throw new FfmpegException(L.T("The mask could not be written."), encErr.Result);
        }
        catch
        {
            try { if (!dec.HasExited) dec.Kill(true); } catch { }
            try { if (!enc.HasExited) enc.Kill(true); } catch { }
            try { File.Delete(output); } catch { }
            throw;
        }
    }

    private static DenseTensor<float> Zero() => new(new float[1], [1, 1, 1, 1]);

    /// <summary>Recommended by the RVM authors: the network works internally at roughly 256–512 px.</summary>
    private static float DownsampleRatio(int w, int h) => Math.Clamp(384f / Math.Max(w, h), 0.2f, 1f);

    private static bool ReadExactly(Stream s, byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = s.Read(buffer, read, buffer.Length - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}
