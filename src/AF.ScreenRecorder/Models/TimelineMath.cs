namespace AF.ScreenRecorder.Models;

public sealed record VideoClipLayout(VideoClip Clip, int Index, double Start, double End, double TransitionIn)
{
    public double Duration => End - Start;
}

/// <summary>
/// The single source of truth for where clips sit on the output timeline.
/// Used by the timeline UI, the preview and the FFmpeg render graph, so all three always agree.
/// </summary>
public static class TimelineMath
{
    public const double MinClipLength = 0.2;
    public const double MinTransition = 0.05;
    /// <summary>A transition may use at most this share of either neighbouring clip.</summary>
    public const double MaxTransitionShare = 0.45;

    public static List<VideoClipLayout> Layout(IList<VideoClip> clips)
    {
        var result = new List<VideoClipLayout>(clips.Count);
        double cursor = 0, prevDuration = 0;
        for (int i = 0; i < clips.Count; i++)
        {
            var c = clips[i];
            double d = c.Duration;
            double tr = EffectiveTransition(c, i, prevDuration);
            double start = i == 0 ? 0 : cursor - tr;
            double end = start + d;
            result.Add(new VideoClipLayout(c, i, start, end, tr));
            cursor = end;
            prevDuration = d;
        }
        return result;
    }

    public static double EffectiveTransition(VideoClip clip, int index, double previousDuration)
    {
        if (index == 0 || clip.Transition == TransitionKind.None) return 0;
        double tr = Math.Min(clip.TransitionDuration, Math.Min(previousDuration, clip.Duration) * MaxTransitionShare);
        return tr < MinTransition ? 0 : Math.Round(tr, 3);
    }

    public static double VideoDuration(IList<VideoClipLayout> layout) => layout.Count == 0 ? 0 : layout[^1].End;

    /// <summary>Total length of the rendered movie: defined by the video track.</summary>
    public static double OutputDuration(Project p) => VideoDuration(Layout(p.VideoClips));

    /// <summary>Furthest point used by any track (for the timeline width).</summary>
    public static double ContentEnd(Project p)
    {
        double end = OutputDuration(p);
        foreach (var t in p.TextClips) end = Math.Max(end, t.End);
        foreach (var s in p.ShapeClips) end = Math.Max(end, s.End);
        foreach (var a in p.AudioClips) end = Math.Max(end, a.End);
        return end;
    }

    /// <summary>Finds which clip is visible at time t. During a transition the clip that dominates is returned.</summary>
    public static (VideoClipLayout? Clip, double SourceTime) Locate(IList<VideoClipLayout> layout, double t)
    {
        if (layout.Count == 0) return (null, 0);
        t = Math.Max(0, t);
        VideoClipLayout? hit = null;
        for (int i = 0; i < layout.Count; i++)
        {
            var l = layout[i];
            if (t < l.Start) break;
            if (t < l.End || i == layout.Count - 1)
            {
                hit = l;
                // inside the incoming transition of the next clip? switch at its midpoint
                if (i + 1 < layout.Count)
                {
                    var n = layout[i + 1];
                    if (t >= n.Start + n.TransitionIn / 2) hit = n;
                }
                if (hit == l && i > 0 && t < l.Start + l.TransitionIn / 2) hit = layout[i - 1];
                break;
            }
        }
        hit ??= layout[^1];
        double local = Math.Clamp(t - hit.Start, 0, Math.Max(0, hit.Duration - 0.001));
        return (hit, hit.Clip.In + local);
    }
}
