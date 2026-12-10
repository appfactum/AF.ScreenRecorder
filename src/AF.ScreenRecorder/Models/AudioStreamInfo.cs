namespace AF.ScreenRecorder.Models;

/// <summary>An audio stream inside a video source (stream index = position in <see cref="MediaSource.AudioStreams"/>).</summary>
public sealed class AudioStreamInfo
{
    public string Label { get; set; } = "Audio";
    /// <summary>Microphone streams get their own volume control in the editor.</summary>
    public bool IsMicrophone { get; set; }
    /// <summary>
    /// The stream is edited on the separate voice track (<see cref="VoiceClip"/>) instead of being part of
    /// the video clip's own sound. It stays inside the video file, so it is always in sync with the picture.
    /// </summary>
    public bool SeparateTrack { get; set; }

    public static AudioStreamInfo SystemAudio() => new() { Label = "System audio" };
    public static AudioStreamInfo Mic() => new() { Label = "Microphone", IsMicrophone = true };
}
