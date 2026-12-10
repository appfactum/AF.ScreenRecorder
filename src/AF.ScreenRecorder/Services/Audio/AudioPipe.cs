using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;

namespace AF.ScreenRecorder.Services.Audio;

/// <summary>
/// Streams captured PCM into a named pipe that FFmpeg reads as a live input.
/// Audio captured before FFmpeg connects is dropped, so audio and video start together.
/// Loopback capture delivers nothing while the PC is silent – with <c>fillSilence</c> the gaps are
/// filled with zeros so the audio track keeps its real-time length (and stays in sync).
/// </summary>
public sealed class AudioPipe : IDisposable
{
    private readonly WasapiCapture _capture;
    private readonly bool _fillSilence;
    private readonly string _name = "afdvr_" + Guid.NewGuid().ToString("N")[..12];
    private readonly ConcurrentQueue<byte[]> _queue = new();
    private NamedPipeServerStream? _server;
    private Thread? _thread;
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _connected, _stop;

    public AudioPipe(WasapiCapture capture, bool fillSilence)
    {
        _capture = capture;
        _fillSilence = fillSilence;
    }

    public string PipePath => $@"\\.\pipe\{_name}";
    public PcmFormat Format => _capture.Format ?? throw new InvalidOperationException("Capture not started.");

    /// <summary>Creates the pipe (must happen before FFmpeg starts) and begins forwarding.</summary>
    public void Open()
    {
        _server = new NamedPipeServerStream(_name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        _capture.DataAvailable += OnData;
        _thread = new Thread(Run) { IsBackground = true, Name = "AudioPipe" };
        _thread.Start();
    }

    private void OnData(byte[] data)
    {
        if (_connected && !_stop) _queue.Enqueue(data);
    }

    private void Run()
    {
        try
        {
            // async wait so Dispose() can cancel it even if FFmpeg never connects
            _server!.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();
            _connected = true;
            var clock = Stopwatch.StartNew();
            var fmt = Format;
            long written = 0;
            double maxLag = fmt.BytesPerSecond * 0.05; // fill only if more than 50 ms behind real time
            byte[]? silence = null;

            while (!_stop)
            {
                bool any = false;
                while (_queue.TryDequeue(out var buf))
                {
                    _server.Write(buf, 0, buf.Length);
                    written += buf.Length;
                    any = true;
                }
                if (_fillSilence && !any)
                {
                    long expected = (long)(clock.Elapsed.TotalSeconds * fmt.BytesPerSecond);
                    long missing = expected - written;
                    if (missing > maxLag)
                    {
                        missing -= missing % fmt.BlockAlign;
                        silence = silence != null && silence.Length >= missing ? silence : new byte[Math.Max(missing, fmt.BytesPerSecond / 10)];
                        _server.Write(silence, 0, (int)missing);
                        written += missing;
                    }
                }
                Thread.Sleep(5);
            }
        }
        catch (IOException) { /* FFmpeg closed the pipe */ }
        catch (ObjectDisposedException) { /* disposed while waiting */ }
        catch (InvalidOperationException) { /* pipe broken */ }
        catch (OperationCanceledException) { /* stopped before FFmpeg connected */ }
    }

    public void Dispose()
    {
        _stop = true;
        _capture.DataAvailable -= OnData;
        _cts.Cancel();
        try { _server?.Dispose(); } catch { /* ignore */ }
        _thread?.Join(1000);
    }
}
