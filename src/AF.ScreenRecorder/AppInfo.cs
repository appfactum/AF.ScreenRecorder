namespace AF.ScreenRecorder;

/// <summary>Product names and identifiers used throughout the application.</summary>
public static class AppInfo
{
    /// <summary>Full product name.</summary>
    public const string Name = "AF.SCREENRECORDER";
    /// <summary>Short product name ("AF.SCREENRECORDER aka AF.DVR - 1").</summary>
    public const string ShortName = "AF.DVR - 1";
    public const string Title = Name + " · " + ShortName;
    /// <summary>Executable file name.</summary>
    public const string ExeName = "AF.ScreenRecorder.exe";
    /// <summary>Project file extension.</summary>
    public const string ProjectExtension = ".afdvr";
    /// <summary>Folder name below %AppData% / %LocalAppData%.</summary>
    public const string DataFolderName = "AF.ScreenRecorder";

    public static string Version =>
        typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
}
