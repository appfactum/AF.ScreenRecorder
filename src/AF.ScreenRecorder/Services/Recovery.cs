using System.IO;
using System.Text;
using System.Text.Json;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Crash safety:
/// <list type="bullet">
/// <item>Autosave – the open project is written to %LocalAppData%\AF.ScreenRecorder\Autosave regularly and
///       removed when the program is closed normally or the project is saved. A leftover file means the program
///       did not end properly, and the editor offers to restore it.</item>
/// <item>Recording journal – while recording, the files being written are listed in "recording.journal.json".
///       Recordings are Matroska files, which stay readable even when the recording is cut off; after a crash
///       they are repaired (remuxed) and can be imported again.</item>
/// </list>
/// </summary>
public static class Recovery
{
    private static string AutosaveFolder => Path.Combine(AppSettings.LocalFolder, "Autosave");
    public static string AutosaveFile => Path.Combine(AutosaveFolder, "autosave" + AppInfo.ProjectExtension);
    private static string AutosaveInfoFile => Path.Combine(AutosaveFolder, "autosave.json");
    private static string JournalFile => Path.Combine(AppSettings.LocalFolder, "recording.journal.json");

    /// <summary>Seconds between two autosaves (only when something changed).</summary>
    public const int AutosaveSeconds = 45;

    public sealed record AutosaveInfo(string? ProjectPath, DateTime SavedAt);

    // ------------------------------------------------------------------ autosave

    public static void WriteAutosave(string projectJson, string? projectPath)
    {
        try
        {
            Directory.CreateDirectory(AutosaveFolder);
            string tmp = AutosaveFile + ".tmp";
            File.WriteAllText(tmp, projectJson, new UTF8Encoding(false));
            File.Move(tmp, AutosaveFile, true); // never leave a half-written autosave behind
            File.WriteAllText(AutosaveInfoFile, JsonSerializer.Serialize(new AutosaveInfo(projectPath, DateTime.Now)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next try in a few seconds */ }
    }

    public static void DeleteAutosave()
    {
        try { File.Delete(AutosaveFile); } catch { /* ignore */ }
        try { File.Delete(AutosaveInfoFile); } catch { /* ignore */ }
    }

    /// <summary>The autosave left over from a session that did not end properly, or null.</summary>
    public static (string Json, AutosaveInfo Info)? FindAutosave()
    {
        try
        {
            if (!File.Exists(AutosaveFile)) return null;
            var json = File.ReadAllText(AutosaveFile);
            AutosaveInfo info = File.Exists(AutosaveInfoFile)
                ? JsonSerializer.Deserialize<AutosaveInfo>(File.ReadAllText(AutosaveInfoFile)) ?? new AutosaveInfo(null, File.GetLastWriteTime(AutosaveFile))
                : new AutosaveInfo(null, File.GetLastWriteTime(AutosaveFile));
            var p = Project.FromJson(json);
            if (p.IsEmpty) { DeleteAutosave(); return null; }
            return (json, info);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            DeleteAutosave();
            return null;
        }
    }

    // ------------------------------------------------------------------ recording journal

    public sealed class JournalEntry
    {
        public string Path { get; set; } = "";
        public List<AudioStreamInfo> AudioStreams { get; set; } = new();
        public string? CameraPath { get; set; }
        public string? CameraDevice { get; set; }
        public double CameraOffset { get; set; }
    }

    /// <summary>Called by the recorder whenever a segment starts or ends.</summary>
    public static void WriteJournal(IEnumerable<RecordedSegment> segments, string? cameraDevice)
    {
        try
        {
            var list = segments.Select(s => new JournalEntry
            {
                Path = s.Path,
                AudioStreams = s.AudioStreams.ToList(),
                CameraPath = s.Camera?.Path ?? (cameraDevice != null ? System.IO.Path.ChangeExtension(s.Path, ".camera.mkv") : null),
                CameraDevice = s.Camera?.Device ?? cameraDevice,
                CameraOffset = s.Camera?.Offset ?? 0,
            }).ToList();
            Directory.CreateDirectory(AppSettings.LocalFolder);
            File.WriteAllText(JournalFile, JsonSerializer.Serialize(list, Project.JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    /// <summary>The recording finished normally (imported or discarded).</summary>
    public static void ClearJournal()
    {
        try { File.Delete(JournalFile); } catch { /* ignore */ }
    }

    /// <summary>Recordings of a session that crashed, whose files still exist.</summary>
    public static List<JournalEntry> FindInterruptedRecordings()
    {
        try
        {
            if (!File.Exists(JournalFile)) return new();
            var list = JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(JournalFile), Project.JsonOptions) ?? new();
            list = list.Where(e => File.Exists(e.Path) && new FileInfo(e.Path).Length > 4096).ToList();
            if (list.Count == 0) ClearJournal();
            return list;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            ClearJournal();
            return new();
        }
    }

    /// <summary>
    /// Repairs a cut-off Matroska file: a stream copy writes the missing duration and index.
    /// Returns the repaired file (next to the original, which is kept until the copy succeeded).
    /// </summary>
    public static async Task<string> RepairAsync(string path, CancellationToken ct = default)
    {
        string repaired = System.IO.Path.ChangeExtension(path, null) + "_recovered.mkv";
        try
        {
            await Ffmpeg.RunAsync(["-hide_banner", "-y", "-err_detect", "ignore_err", "-fflags", "+genpts+discardcorrupt",
                                   "-i", path, "-map", "0", "-c", "copy", repaired], null, ct);
        }
        catch (FfmpegException)
        {
            try { File.Delete(repaired); } catch { /* ignore */ }
            return path; // could not be remuxed – try the original as it is
        }
        if (!File.Exists(repaired) || new FileInfo(repaired).Length < 4096) return path;

        // keep the sidecar files (clicks, keys, cursor) with the repaired recording
        foreach (var (from, to) in new[]
                 {
                     (ScreenCapture.ClickSidecarPath(path), ScreenCapture.ClickSidecarPath(repaired)),
                     (ScreenCapture.MetaSidecarPath(path), ScreenCapture.MetaSidecarPath(repaired)),
                     (ScreenCapture.CursorSidecarPath(path), ScreenCapture.CursorSidecarPath(repaired)),
                 })
            if (File.Exists(from)) try { File.Move(from, to, true); } catch { /* ignore */ }
        try { File.Delete(path); } catch { /* ignore */ }
        return repaired;
    }
}
