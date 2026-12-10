using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace AF.ScreenRecorder.Models;

/// <summary>
/// Sound processing of a voice clip ("make the speaker sound professional"). The settings apply to the whole clip;
/// every clip can have its own. <see cref="ToFilter"/> turns them into one FFmpeg filter chain that is used for the
/// export, the playback preview and the live preview of the settings dialog – so what you hear is what you get.
///
/// Signal flow (the usual order of a broadcast voice chain):
/// high-pass → de-hum → noise reduction → de-click → noise gate → de-plosive → de-esser → EQ → compressor → leveler →
/// output gain → limiter.
/// </summary>
public sealed class VoiceEnhancement : ObservableObject
{
    private bool _enabled = true;
    // clean-up
    private bool _highPassOn = true; private double _highPassFreq = 80;
    private bool _deHumOn; private int _humFreq = 50;
    private bool _noiseOn = true; private double _noiseReduction = 12; private double _noiseFloor = -50; private bool _noiseTrack = true;
    private bool _deClickOn;
    private bool _gateOn; private double _gateThreshold = -45; private double _gateRange = 18; private double _gateRelease = 200;
    private bool _dePlosiveOn; private double _plosiveAmount = 0.5;
    private bool _deEsserOn = true; private double _deEsserIntensity = 0.4; private double _deEsserFrequency = 0.5;
    // tone
    private bool _eqOn = true; private double _warmth = 1.5; private double _mud = -2; private double _presence = 2.5; private double _air = 1.5;
    // dynamics
    private bool _compOn = true; private double _compThreshold = -20; private double _compRatio = 3; private double _compAttack = 10;
    private double _compRelease = 150; private double _compMakeup = 3;
    private bool _levelerOn; private double _levelerAmount = 3;
    // output
    private double _gain; private bool _limiterOn = true; private double _limiterCeiling = -1;
    private string _preset = "Natural";

    /// <summary>Master switch: off = the clip sounds exactly like the recording.</summary>
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    /// <summary>Name of the preset the settings came from ("Custom" after a change).</summary>
    public string Preset { get => _preset; set => Set(ref _preset, value ?? "Custom"); }

    public bool HighPassOn { get => _highPassOn; set => Set(ref _highPassOn, value); }
    public double HighPassFreq { get => _highPassFreq; set => Set(ref _highPassFreq, R(Math.Clamp(value, 40, 250))); }

    public bool DeHumOn { get => _deHumOn; set => Set(ref _deHumOn, value); }
    /// <summary>Mains frequency: 50 Hz (Europe) or 60 Hz (America).</summary>
    public int HumFreq { get => _humFreq; set => Set(ref _humFreq, value == 60 ? 60 : 50); }

    public bool NoiseOn { get => _noiseOn; set => Set(ref _noiseOn, value); }
    /// <summary>Noise reduction in dB (afftdn nr).</summary>
    public double NoiseReduction { get => _noiseReduction; set => Set(ref _noiseReduction, R(Math.Clamp(value, 1, 40))); }
    /// <summary>Level of the background noise in dBFS (afftdn nf).</summary>
    public double NoiseFloor { get => _noiseFloor; set => Set(ref _noiseFloor, R(Math.Clamp(value, -80, -20))); }
    /// <summary>Follow changing background noise (afftdn tn).</summary>
    public bool NoiseTrack { get => _noiseTrack; set => Set(ref _noiseTrack, value); }

    public bool DeClickOn { get => _deClickOn; set => Set(ref _deClickOn, value); }

    public bool GateOn { get => _gateOn; set => Set(ref _gateOn, value); }
    /// <summary>Below this level (dBFS) the gate closes.</summary>
    public double GateThreshold { get => _gateThreshold; set => Set(ref _gateThreshold, R(Math.Clamp(value, -80, -10))); }
    /// <summary>How much quieter the closed gate makes the signal (dB, positive).</summary>
    public double GateRange { get => _gateRange; set => Set(ref _gateRange, R(Math.Clamp(value, 3, 60))); }
    public double GateRelease { get => _gateRelease; set => Set(ref _gateRelease, R(Math.Clamp(value, 20, 1000))); }

    public bool DePlosiveOn { get => _dePlosiveOn; set => Set(ref _dePlosiveOn, value); }
    /// <summary>0 … 1: how strongly "p" and "b" pops are reduced.</summary>
    public double PlosiveAmount { get => _plosiveAmount; set => Set(ref _plosiveAmount, R(Math.Clamp(value, 0, 1), 2)); }

    public bool DeEsserOn { get => _deEsserOn; set => Set(ref _deEsserOn, value); }
    public double DeEsserIntensity { get => _deEsserIntensity; set => Set(ref _deEsserIntensity, R(Math.Clamp(value, 0, 1), 2)); }
    /// <summary>0 … 1: where the sibilance is detected (low = darker voices, high = brighter voices).</summary>
    public double DeEsserFrequency { get => _deEsserFrequency; set => Set(ref _deEsserFrequency, R(Math.Clamp(value, 0, 1), 2)); }

    public bool EqOn { get => _eqOn; set => Set(ref _eqOn, value); }
    /// <summary>Low shelf at 150 Hz (dB).</summary>
    public double Warmth { get => _warmth; set => Set(ref _warmth, R(Math.Clamp(value, -9, 9))); }
    /// <summary>Bell at 300 Hz (dB) – negative values remove boxy / muddy sound.</summary>
    public double Mud { get => _mud; set => Set(ref _mud, R(Math.Clamp(value, -12, 6))); }
    /// <summary>Bell at 3.5 kHz (dB) – speech intelligibility.</summary>
    public double Presence { get => _presence; set => Set(ref _presence, R(Math.Clamp(value, -9, 9))); }
    /// <summary>High shelf at 10 kHz (dB) – openness, "air".</summary>
    public double Air { get => _air; set => Set(ref _air, R(Math.Clamp(value, -9, 9))); }

    public bool CompOn { get => _compOn; set => Set(ref _compOn, value); }
    public double CompThreshold { get => _compThreshold; set => Set(ref _compThreshold, R(Math.Clamp(value, -50, 0))); }
    public double CompRatio { get => _compRatio; set => Set(ref _compRatio, R(Math.Clamp(value, 1, 20))); }
    public double CompAttack { get => _compAttack; set => Set(ref _compAttack, R(Math.Clamp(value, 0.1, 200))); }
    public double CompRelease { get => _compRelease; set => Set(ref _compRelease, R(Math.Clamp(value, 10, 2000))); }
    public double CompMakeup { get => _compMakeup; set => Set(ref _compMakeup, R(Math.Clamp(value, 0, 24))); }

    public bool LevelerOn { get => _levelerOn; set => Set(ref _levelerOn, value); }
    /// <summary>1 … 10: how strongly quiet and loud passages are brought to the same level (speechnorm).</summary>
    public double LevelerAmount { get => _levelerAmount; set => Set(ref _levelerAmount, R(Math.Clamp(value, 1, 10))); }

    /// <summary>Output gain in dB (set by "Normalize" to reach the loudness target).</summary>
    public double Gain { get => _gain; set => Set(ref _gain, R(Math.Clamp(value, -24, 30))); }
    public bool LimiterOn { get => _limiterOn; set => Set(ref _limiterOn, value); }
    /// <summary>Highest peak level in dBFS.</summary>
    public double LimiterCeiling { get => _limiterCeiling; set => Set(ref _limiterCeiling, R(Math.Clamp(value, -12, 0))); }

    [JsonIgnore] public bool IsActive => Enabled;

    private static double R(double v, int digits = 1) => Math.Round(v, digits);
    private static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    private static double Lin(double db) => Math.Pow(10, db / 20);

    /// <summary>
    /// The FFmpeg filter chain (mono, 48 kHz, float) or "" when the processing is off.
    /// <paramref name="withOutput"/> = false leaves out gain and limiter (used to measure the loudness for "Normalize").
    /// </summary>
    public string ToFilter(bool withOutput = true)
    {
        if (!Enabled) return "";
        var f = new List<string>();
        if (HighPassOn) f.Add($"highpass=f={F(HighPassFreq)}:p=2");
        if (DeHumOn)
            for (int h = 1; h <= 4; h++) f.Add($"bandreject=f={HumFreq * h}:width_type=q:w=8");
        if (NoiseOn) f.Add($"afftdn=nr={F(NoiseReduction)}:nf={F(NoiseFloor)}:tn={(NoiseTrack ? 1 : 0)}");
        if (DeClickOn) f.Add("adeclick");
        if (GateOn)
            f.Add($"agate=threshold={F(Math.Clamp(Lin(GateThreshold), 0.00001, 1))}:range={F(Math.Clamp(Lin(-GateRange), 0, 1))}" +
                  $":ratio=4:attack=5:release={F(GateRelease)}");
        if (DePlosiveOn && PlosiveAmount > 0.01)
        {
            // two-band compander: below 150 Hz levels above −30 dBFS are compressed hard and fast (ratio up to 8:1),
            // the voice band above stays untouched. (mcompand behaves the same in all FFmpeg versions – unlike
            // adynamicequalizer, whose options changed incompatibly in FFmpeg 7.)
            double outDb = Math.Round(-30 + 30 / (1 + PlosiveAmount * 7), 1);
            f.Add($"mcompand=args='0.002,0.08 6 -90/-90,-30/-30,0/{F(outDb)} 150 | 0.005,0.1 6 -90/-90,0/0 20000'");
        }
        if (DeEsserOn && DeEsserIntensity > 0.01)
            f.Add($"deesser=i={F(DeEsserIntensity)}:m=0.5:f={F(DeEsserFrequency)}:s=o");
        if (EqOn)
        {
            if (Math.Abs(Warmth) > 0.05) f.Add($"lowshelf=f=150:g={F(Warmth)}");
            if (Math.Abs(Mud) > 0.05) f.Add($"equalizer=f=300:t=q:w=1.2:g={F(Mud)}");
            if (Math.Abs(Presence) > 0.05) f.Add($"equalizer=f=3500:t=q:w=1:g={F(Presence)}");
            if (Math.Abs(Air) > 0.05) f.Add($"highshelf=f=10000:g={F(Air)}");
        }
        if (CompOn)
            f.Add($"acompressor=threshold={F(Math.Clamp(Lin(CompThreshold), 0.000976563, 1))}:ratio={F(CompRatio)}" +
                  $":attack={F(CompAttack)}:release={F(CompRelease)}:makeup={F(Math.Clamp(Lin(CompMakeup), 1, 64))}:knee=2.8");
        if (LevelerOn) f.Add($"speechnorm=e={F(LevelerAmount)}:c={F(LevelerAmount)}:p=0.9");
        if (withOutput)
        {
            if (Math.Abs(Gain) > 0.05) f.Add($"volume={F(Gain)}dB");
            if (LimiterOn) f.Add($"alimiter=limit={F(Math.Clamp(Lin(LimiterCeiling), 0.0625, 1))}:attack=5:release=50:level=0:latency=1");
        }
        return string.Join(",", f);
    }

    public VoiceEnhancement Clone() =>
        System.Text.Json.JsonSerializer.Deserialize<VoiceEnhancement>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;

    /// <summary>Copies all settings of <paramref name="other"/> into this object (keeps the object, so bindings stay alive).</summary>
    public void CopyFrom(VoiceEnhancement other)
    {
        foreach (var p in typeof(VoiceEnhancement).GetProperties())
            if (p.CanWrite && p.CanRead && p.GetCustomAttributes(typeof(JsonIgnoreAttribute), false).Length == 0)
                p.SetValue(this, p.GetValue(other));
    }

    /// <summary>Short description for the timeline badge / properties.</summary>
    [JsonIgnore] public string Summary => L.T(!Enabled ? "Off" : Preset);

    // ---------------- presets ----------------

    public static IReadOnlyList<string> PresetNames { get; } = ["Natural", "Podcast", "Broadcast", "Noisy room", "Soft & warm", "Clean only"];

    public static VoiceEnhancement CreatePreset(string name)
    {
        var e = new VoiceEnhancement();
        switch (name)
        {
            case "Podcast":
                e.NoiseReduction = 14; e.GateOn = true; e.GateRange = 12; e.DePlosiveOn = true; e.PlosiveAmount = 0.5;
                e.DeEsserIntensity = 0.5; e.Warmth = 2.5; e.Mud = -3; e.Presence = 3; e.Air = 2.5;
                e.CompThreshold = -22; e.CompRatio = 3.5; e.CompAttack = 8; e.CompRelease = 120; e.CompMakeup = 5;
                e.LevelerOn = true; e.LevelerAmount = 2.5;
                break;
            case "Broadcast":
                e.HighPassFreq = 100; e.NoiseReduction = 15; e.GateOn = true; e.GateRange = 15; e.DePlosiveOn = true; e.PlosiveAmount = 0.6;
                e.DeEsserIntensity = 0.6; e.Warmth = 3; e.Mud = -4; e.Presence = 4; e.Air = 3;
                e.CompThreshold = -26; e.CompRatio = 5; e.CompAttack = 5; e.CompRelease = 100; e.CompMakeup = 8;
                e.LevelerOn = true; e.LevelerAmount = 4; e.LimiterCeiling = -1;
                break;
            case "Noisy room":
                e.HighPassFreq = 110; e.DeHumOn = true; e.NoiseReduction = 24; e.NoiseFloor = -40; e.DeClickOn = true;
                e.GateOn = true; e.GateThreshold = -48; e.GateRange = 24; e.DeEsserIntensity = 0.4;
                e.Warmth = 1; e.Mud = -3; e.Presence = 3; e.Air = 0.5;
                e.CompThreshold = -22; e.CompRatio = 3; e.CompMakeup = 4;
                break;
            case "Soft & warm":
                e.HighPassFreq = 70; e.NoiseReduction = 10; e.DeEsserIntensity = 0.6; e.DeEsserFrequency = 0.4;
                e.Warmth = 3.5; e.Mud = -1.5; e.Presence = 1; e.Air = 0.5;
                e.CompThreshold = -18; e.CompRatio = 2.5; e.CompAttack = 15; e.CompRelease = 200; e.CompMakeup = 3;
                break;
            case "Clean only":
                e.DeEsserOn = false; e.EqOn = false; e.CompOn = false; e.NoiseReduction = 14;
                break;
            default: // Natural
                name = "Natural";
                break;
        }
        e.Preset = name;
        return e;
    }
}
