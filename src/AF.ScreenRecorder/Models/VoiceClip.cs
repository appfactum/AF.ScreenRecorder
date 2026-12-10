using System.Text.Json.Serialization;

namespace AF.ScreenRecorder.Models;

/// <summary>
/// A part of a microphone recording on the voice track. It is linked to a video clip and normally plays in sync
/// with it: its position on the timeline is derived from that clip, so cutting, splitting, reordering or deleting
/// the video also cuts / moves the voice. It can also be dragged to another place (e.g. onto a black clip),
/// see <see cref="Offset"/>. <see cref="In"/> / <see cref="Out"/> (source time) allow trimming the
/// voice on its own; only the part that overlaps the video clip is heard.
/// </summary>
public sealed class VoiceClip : ObservableObject
{
    private double _in, _out, _volume = 1, _fadeIn = 0.05, _fadeOut = 0.05;
    private string _sourceName = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>The video clip this voice belongs to.</summary>
    private string _videoClipId = "";
    public string VideoClipId { get => _videoClipId; set => Set(ref _videoClipId, value ?? ""); }
    public string SourceId { get; set; } = "";
    /// <summary>Index of the audio stream in the source file (0 = first audio stream).</summary>
    public int StreamIndex { get; set; }

    public double In { get => _in; set => Set(ref _in, Math.Round(Math.Max(0, value), 3)); }

    private double? _offset;
    /// <summary>
    /// null = in sync with its own recording (position follows the picture of the linked clip).
    /// A value = placed freely: starts this many seconds after the start of the linked clip (e.g. moved onto a
    /// black clip) and plays <see cref="In"/> … <see cref="Out"/>; it moves with that clip and is cut at its end.
    /// </summary>
    public double? Offset { get => _offset; set { if (Set(ref _offset, value is double v ? Math.Round(v, 3) : null)) Raise(nameof(IsSynced)); } }

    [JsonIgnore] public bool IsSynced => Offset == null;
    public double Out { get => _out; set => Set(ref _out, Math.Round(Math.Max(0, value), 3)); }
    /// <summary>0 … 2 (100 % = 1).</summary>
    public double Volume { get => _volume; set => Set(ref _volume, Math.Clamp(value, 0, 2)); }
    public double FadeIn { get => _fadeIn; set => Set(ref _fadeIn, Math.Max(0, value)); }
    public double FadeOut { get => _fadeOut; set => Set(ref _fadeOut, Math.Max(0, value)); }

    [JsonIgnore] public string SourceName { get => _sourceName; set => Set(ref _sourceName, value); }

    private VoiceEnhancement? _enhance;
    /// <summary>
    /// Sound processing of this clip (null = none). A change of any setting is reported as a change of this property,
    /// so undo, the preview and the live preview notice it.
    /// </summary>
    public VoiceEnhancement? Enhance
    {
        get => _enhance;
        set
        {
            if (ReferenceEquals(_enhance, value)) return;
            if (_enhance != null) _enhance.PropertyChanged -= OnEnhanceChanged;
            _enhance = value;
            if (_enhance != null) _enhance.PropertyChanged += OnEnhanceChanged;
            Raise();
            Raise(nameof(HasEnhancement));
        }
    }

    [JsonIgnore] public bool HasEnhancement => _enhance is { Enabled: true };

    private void OnEnhanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Raise(nameof(Enhance));
        if (e.PropertyName == nameof(VoiceEnhancement.Enabled)) Raise(nameof(HasEnhancement));
    }

    /// <summary>Key of the waveform cache for exactly this audio stream.</summary>
    [JsonIgnore] public string WaveformKey => WaveKey(SourceId, StreamIndex);
    public static string WaveKey(string sourceId, int streamIndex) => $"{sourceId}#a{streamIndex}";

    public VoiceClip CloneWithNewId()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<VoiceClip>(
            System.Text.Json.JsonSerializer.Serialize(this, Project.JsonOptions), Project.JsonOptions)!;
        c.Id = Guid.NewGuid().ToString("N");
        c.SourceName = SourceName;
        return c;
    }
}

/// <summary>
/// The audible part of a voice clip on the output timeline. FullStart/FullEnd: where the whole voice clip would be
/// (larger than Start/End when a freely placed voice reaches beyond its clip and is cut there).
/// </summary>
public sealed record VoiceSegment(VoiceClip Voice, VideoClipLayout Clip, double Start, double End, double SrcIn, double SrcOut,
    double FullStart, double FullEnd)
{
    public double Duration => End - Start;
    /// <summary>True if the segment reaches the start / end of its video clip (transitions cross-fade there).</summary>
    public bool AtClipStart => Start <= Clip.Start + 0.0005;
    public bool AtClipEnd => End >= Clip.End - 0.0005;
}

public static class VoiceMath
{
    /// <summary>Where each voice clip is heard: the overlap of its source range with its video clip.</summary>
    public static List<VoiceSegment> Layout(Project p, IList<VideoClipLayout> layout)
    {
        var byId = new Dictionary<string, VideoClipLayout>();
        foreach (var l in layout) byId[l.Clip.Id] = l;
        var result = new List<VoiceSegment>();
        foreach (var v in p.VoiceClips)
        {
            if (!byId.TryGetValue(v.VideoClipId, out var l)) continue;
            if (v.Offset is double off)
            {
                // freely placed: anchored at the clip start + offset, cut to the clip's span
                double s0 = l.Start + off, e0 = s0 + (v.Out - v.In);
                double from = Math.Max(s0, l.Start), to = Math.Min(e0, l.End);
                if (to - from < 0.02) continue;
                double srcIn = v.In + (from - s0);
                result.Add(new VoiceSegment(v, l, from, to, srcIn, srcIn + (to - from), s0, e0));
            }
            else
            {
                // in sync with the picture: the overlap of the voice's source range with the clip's range
                double a = Math.Max(v.In, l.Clip.In), b = Math.Min(v.Out, l.Clip.Out);
                if (b - a < 0.02) continue;
                double start = l.Start + (a - l.Clip.In);
                result.Add(new VoiceSegment(v, l, start, start + (b - a), a, b, start, start + (b - a)));
            }
        }
        return result;
    }

    /// <summary>Creates the voice clips for a new video clip (one per separate microphone stream).</summary>
    public static IEnumerable<VoiceClip> CreateFor(VideoClip clip, MediaSource source)
    {
        for (int k = 0; k < source.AudioStreams.Count; k++)
            if (source.AudioStreams[k].SeparateTrack)
                yield return new VoiceClip
                {
                    VideoClipId = clip.Id, SourceId = source.Id, StreamIndex = k,
                    In = 0, Out = Math.Round(source.Duration, 3), SourceName = source.DisplayName,
                };
    }
}
