using System.IO;
using System.Text.Json;

namespace AF.ScreenRecorder.Services;

/// <summary>User settings stored in %AppData%\AF.ScreenRecorder\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>User interface language: "en" or "de"; null = follow Windows on first start.</summary>
    public string? Language { get; set; }
    public int RecordFps { get; set; } = 30;
    public bool ShowCursor { get; set; } = true;
    public bool Countdown { get; set; } = true;
    public bool RecordSystemAudio { get; set; } = true;
    /// <summary>Remember mouse clicks so the editor can show click effects.</summary>
    public bool RecordClicks { get; set; } = true;
    /// <summary>Record keyboard shortcuts for the key overlay.</summary>
    public bool RecordKeys { get; set; } = true;
    /// <summary>Also record single special keys (Enter, Esc, Tab, F keys).</summary>
    public bool RecordSpecialKeys { get; set; } = true;
    /// <summary>Record the cursor separately (editable in the editor: size, smoothing, hide when idle).</summary>
    public bool SeparateCursor { get; set; } = true;
    /// <summary>The current brand kit (colours, font, logo, presenter).</summary>
    public Models.BrandKit Brand { get; set; } = new();
    public bool RecordMicrophone { get; set; } = true;
    /// <summary>Last choice of the "Voice track" toggle in the area selection.</summary>
    public bool MicAsVoiceTrack { get; set; }
    /// <summary>null = Windows default microphone.</summary>
    public string? MicrophoneDeviceId { get; set; }
    /// <summary>Last choice of the "Camera" toggle in the area selection: record the camera onto the camera track.</summary>
    public bool RecordCamera { get; set; }
    /// <summary>DirectShow name of the camera (null = the first camera found).</summary>
    public string? CameraDevice { get; set; }
    /// <summary>"1280x720", "1920x1080", "640x480" or "Default" (the camera's own format).</summary>
    public string CameraResolution { get; set; } = "1280x720";
    public int CameraFps { get; set; } = 30;
    public string? FfmpegPath { get; set; }
    public string? LastExportFolder { get; set; }
    /// <summary>Folder of the last saved frame (PNG); default: Windows "Pictures".</summary>
    public string? LastSnapshotFolder { get; set; }
    /// <summary>Working folder for recordings, preview files and caches; null = default (%LocalAppData%\AF.ScreenRecorder).</summary>
    public string? WorkFolder { get; set; }
    /// <summary>Most recently opened / saved project files, newest first.</summary>
    public List<string> RecentProjects { get; set; } = new();

    /// <summary>How many entries are kept (the start screen shows the first 3 that still exist).</summary>
    public const int MaxRecentProjects = 10;

    public void AddRecentProject(string path)
    {
        try { path = Path.GetFullPath(path); } catch { return; }
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > MaxRecentProjects) RecentProjects.RemoveRange(MaxRecentProjects, RecentProjects.Count - MaxRecentProjects);
        Save();
    }

    public void RemoveRecentProject(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public static string AppDataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.DataFolderName);

    public static string LocalFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.DataFolderName);

    /// <summary>Default working folder (used when none is set or the chosen one is not available).</summary>
    public static string DefaultWorkFolder => LocalFolder;

    /// <summary>The working folder actually in use.</summary>
    public static string WorkFolderPath
    {
        get
        {
            var w = Current.WorkFolder;
            if (!string.IsNullOrWhiteSpace(w))
            {
                try { return Directory.CreateDirectory(w).FullName; }
                catch { /* drive missing / no access → fall back to the default */ }
            }
            return Directory.CreateDirectory(LocalFolder).FullName;
        }
    }

    public static string RecordingsFolder => Directory.CreateDirectory(Path.Combine(WorkFolderPath, "Recordings")).FullName;
    public static string CacheFolder => Directory.CreateDirectory(Path.Combine(WorkFolderPath, "Cache")).FullName;
    public static string TempFolder => Directory.CreateDirectory(Path.Combine(WorkFolderPath, "Temp")).FullName;

    /// <summary>Checks that files can be created in the folder (creates it if necessary).</summary>
    public static bool IsWritable(string folder, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".afdvr_write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>"123 GB free" for the drive of the folder (empty if unknown, e.g. network paths).</summary>
    public static string FreeSpaceText(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return "";
            double gb = new DriveInfo(root).AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0;
            return gb >= 10 ? L.F("{0:0} GB free", gb) : L.F("{0:0.0} GB free", gb);
        }
        catch { return ""; }
    }

    private static string FilePath => Path.Combine(AppDataFolder, "settings.json");

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are not critical */ }
    }
}
