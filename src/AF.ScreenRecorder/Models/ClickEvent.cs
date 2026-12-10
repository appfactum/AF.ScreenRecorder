namespace AF.ScreenRecorder.Models;

public enum ClickKind { Left, Double, Right }

/// <summary>A mouse click recorded during a screen recording (time and position inside the source video).</summary>
public sealed class ClickEvent
{
    /// <summary>Seconds from the start of the source file.</summary>
    public double T { get; set; }
    /// <summary>Position in source video pixels.</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public ClickKind Kind { get; set; }
}
