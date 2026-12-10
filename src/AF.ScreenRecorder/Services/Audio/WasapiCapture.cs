using System.Runtime.InteropServices;

namespace AF.ScreenRecorder.Services.Audio;

public sealed record AudioDevice(string Id, string Name);

/// <summary>PCM layout delivered by a capture device (= its shared-mode mix format).</summary>
public sealed record PcmFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public int BlockAlign => Channels * BitsPerSample / 8;
    public int BytesPerSecond => SampleRate * BlockAlign;

    /// <summary>Matching FFmpeg raw format name for "-f".</summary>
    public string FfmpegFormat => IsFloat
        ? (BitsPerSample == 64 ? "f64le" : "f32le")
        : BitsPerSample switch { 8 => "u8", 16 => "s16le", 24 => "s24le", _ => "s32le" };
}

public static class AudioDevices
{
    /// <summary>Active microphones / line-ins.</summary>
    public static List<AudioDevice> GetCaptureDevices() => GetDevices(EDataFlow.Capture);

    public static string? DefaultCaptureDeviceName()
    {
        try
        {
            var en = CoreAudio.CreateEnumerator();
            if (en.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Communications, out var dev) < 0) return null;
            return GetName(dev);
        }
        catch { return null; }
    }

    private static List<AudioDevice> GetDevices(EDataFlow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            var en = CoreAudio.CreateEnumerator();
            if (en.EnumAudioEndpoints(flow, CoreAudio.DEVICE_STATE_ACTIVE, out var col) < 0) return list;
            col.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                if (col.Item(i, out var dev) < 0) continue;
                dev.GetId(out var id);
                list.Add(new AudioDevice(id, GetName(dev) ?? id));
            }
        }
        catch { /* no audio subsystem */ }
        return list;
    }

    internal static string? GetName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(CoreAudio.STGM_READ, out var store) < 0) return null;
        var key = CoreAudio.FriendlyName;
        if (store.GetValue(ref key, out var pv) < 0) return null;
        try
        {
            return pv.vt == CoreAudio.VT_LPWSTR ? Marshal.PtrToStringUni(pv.pointerValue) : null;
        }
        finally { CoreAudio.PropVariantClear(ref pv); }
    }
}

/// <summary>
/// Shared-mode WASAPI capture of a microphone or – with <c>loopback</c> – of everything played on the
/// default output device ("what you hear"). All COM work happens on one dedicated MTA thread.
/// </summary>
public sealed class WasapiCapture : IDisposable
{
    private readonly string? _deviceId;
    private readonly bool _loopback;
    private Thread? _thread;
    private volatile bool _stop;
    private float _peak;

    public PcmFormat? Format { get; private set; }
    public string DeviceName { get; private set; } = "";

    /// <summary>Raised on the capture thread with a fresh copy of the captured bytes.</summary>
    public event Action<byte[]>? DataAvailable;

    /// <summary>0 … 1, decays automatically (for level meters).</summary>
    public float Level
    {
        get
        {
            float p = _peak;
            _peak = p * 0.8f;
            return Math.Min(1, p);
        }
    }

    /// <param name="deviceId">null = default device.</param>
    /// <param name="loopback">true = record the default output device instead of an input.</param>
    public WasapiCapture(string? deviceId, bool loopback)
    {
        _deviceId = deviceId;
        _loopback = loopback;
    }

    /// <summary>Opens the device and starts capturing. Throws if the device is unavailable.</summary>
    public Task StartAsync()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = _loopback ? "SystemAudioCapture" : "MicCapture" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        return ready.Task;
    }

    private void Run(TaskCompletionSource ready)
    {
        IAudioClient? client = null;
        IntPtr mixFormat = IntPtr.Zero;
        try
        {
            var en = CoreAudio.CreateEnumerator();
            IMMDevice device;
            var flow = _loopback ? EDataFlow.Render : EDataFlow.Capture;
            if (!string.IsNullOrEmpty(_deviceId))
                CoreAudio.Check(en.GetDevice(_deviceId, out device), L.T("Opening the audio device"));
            else
                CoreAudio.Check(en.GetDefaultAudioEndpoint(flow, _loopback ? ERole.Multimedia : ERole.Communications, out device),
                    _loopback ? L.T("Finding the default speakers") : L.T("Finding the default microphone"));
            DeviceName = AudioDevices.GetName(device) ?? "";

            var iid = CoreAudio.IID_IAudioClient;
            CoreAudio.Check(device.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out var obj), L.T("Activating the audio client"));
            client = (IAudioClient)obj;
            CoreAudio.Check(client.GetMixFormat(out mixFormat), L.T("Reading the audio format"));
            Format = ParseFormat(mixFormat);

            const long bufferDuration = 2_000_000; // 200 ms in 100-ns units
            uint flags = _loopback ? CoreAudio.AUDCLNT_STREAMFLAGS_LOOPBACK : 0;
            CoreAudio.Check(client.Initialize(CoreAudio.AUDCLNT_SHAREMODE_SHARED, flags, bufferDuration, 0, mixFormat, IntPtr.Zero),
                L.T("Initializing audio capture"));

            var cid = CoreAudio.IID_IAudioCaptureClient;
            CoreAudio.Check(client.GetService(ref cid, out var svc), L.T("Getting the capture client"));
            var capture = (IAudioCaptureClient)svc;
            CoreAudio.Check(client.Start(), L.T("Starting audio capture"));
            ready.TrySetResult();

            int blockAlign = Format.BlockAlign;
            while (!_stop)
            {
                Thread.Sleep(5);
                while (!_stop && capture.GetNextPacketSize(out var packet) >= 0 && packet > 0)
                {
                    if (capture.GetBuffer(out var data, out var frames, out var bufFlags, out _, out _) < 0) break;
                    var bytes = new byte[frames * blockAlign];
                    if ((bufFlags & CoreAudio.AUDCLNT_BUFFERFLAGS_SILENT) == 0 && data != IntPtr.Zero)
                        Marshal.Copy(data, bytes, 0, bytes.Length);
                    capture.ReleaseBuffer(frames);
                    UpdatePeak(bytes);
                    DataAvailable?.Invoke(bytes);
                }
            }
            client.Stop();
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
        }
        finally
        {
            if (mixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormat);
            if (client != null) Marshal.ReleaseComObject(client);
        }
    }

    private static PcmFormat ParseFormat(IntPtr wfx)
    {
        ushort tag = (ushort)Marshal.ReadInt16(wfx, 0);
        int channels = (ushort)Marshal.ReadInt16(wfx, 2);
        int rate = Marshal.ReadInt32(wfx, 4);
        int bits = (ushort)Marshal.ReadInt16(wfx, 14);
        bool isFloat = tag == 3;
        if (tag == 0xFFFE) // WAVE_FORMAT_EXTENSIBLE: SubFormat GUID at offset 24
        {
            var guidBytes = new byte[16];
            Marshal.Copy(wfx + 24, guidBytes, 0, 16);
            isFloat = new Guid(guidBytes) == CoreAudio.SubtypeFloat;
        }
        return new PcmFormat(rate, channels, bits, isFloat);
    }

    private void UpdatePeak(byte[] bytes)
    {
        var f = Format;
        if (f == null || bytes.Length == 0) return;
        float peak = 0;
        if (f.IsFloat && f.BitsPerSample == 32)
        {
            var samples = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
            for (int i = 0; i < samples.Length; i += 4) peak = Math.Max(peak, Math.Abs(samples[i]));
        }
        else if (!f.IsFloat && f.BitsPerSample == 16)
        {
            var samples = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
            for (int i = 0; i < samples.Length; i += 4) peak = Math.Max(peak, Math.Abs(samples[i] / 32768f));
        }
        if (peak > _peak) _peak = peak;
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1000);
        DataAvailable = null;
    }
}
