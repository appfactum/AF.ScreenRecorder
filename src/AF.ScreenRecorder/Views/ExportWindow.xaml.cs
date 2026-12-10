using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using AF.ScreenRecorder.Controls;
using AF.ScreenRecorder.Models;
using AF.ScreenRecorder.Services;

namespace AF.ScreenRecorder.Views;

public partial class ExportWindow : Window
{
    private sealed record Choice(string Name, int Value)
    {
        public override string ToString() => Name;
    }

    private readonly Project _project;
    private CancellationTokenSource? _cts;
    private bool _running;
    private string? _exportedPath;

    public ExportWindow(Project project, string suggestedName)
    {
        _project = project;
        InitializeComponent();

        double duration = TimelineMath.OutputDuration(project);
        SummaryText.Text = $"{project.OutputWidth} × {project.OutputHeight} · {project.Fps} fps · {TimelineControl.FormatTime(duration, true)} min · MP4 (H.264 + AAC)";

        // remembered output folder, default: the Windows "Videos" folder
        var folder = AppSettings.Current.LastExportFolder;
        FolderBox.Text = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) ? folder : DefaultFolder;
        NameBox.Text = Sanitize(suggestedName);

        QualityBox.ItemsSource = new[] { new Choice(L.T("High (best for screen text)"), 18), new Choice(L.T("Standard"), 23), new Choice(L.T("Compact (small file)"), 28) };
        QualityBox.SelectedIndex = 0;

        var res = new List<Choice> { new(L.F("Original ({0} × {1})", project.OutputWidth, project.OutputHeight), project.OutputHeight) };
        foreach (var h in new[] { 1080, 720, 480 })
            if (h < project.OutputHeight) res.Add(new Choice($"{h}p ({Even(project.OutputWidth * (double)h / project.OutputHeight)} × {h})", h));
        ResolutionBox.ItemsSource = res;
        ResolutionBox.SelectedIndex = 0;

        Closing += (_, e) =>
        {
            if (!_running) return;
            if (MessageBox.Show(this, L.T("Cancel the running export?"), L.T("Export"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _cts?.Cancel();
            e.Cancel = true; // the dialog closes itself once FFmpeg has stopped
        };
    }

    private static int Even(double v) => Math.Max(2, (int)Math.Round(v) & ~1);

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    private static string DefaultFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    /// <summary>Folder from the text box (falls back to "Videos" when empty or invalid).</summary>
    private string CurrentFolder()
    {
        var f = FolderBox.Text.Trim().Trim('"');
        if (f.Length == 0) return DefaultFolder;
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(f)); }
        catch { return DefaultFolder; }
    }

    private static void RememberFolder(string folder)
    {
        AppSettings.Current.LastExportFolder = folder;
        AppSettings.Current.Save();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var current = CurrentFolder();
        var dlg = new OpenFolderDialog
        {
            Title = L.T("Choose the output folder"),
            InitialDirectory = Directory.Exists(current) ? current : DefaultFolder,
        };
        if (dlg.ShowDialog(this) != true) return;
        FolderBox.Text = dlg.FolderName;
        RememberFolder(dlg.FolderName);
    }

    private void FolderBox_LostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        var f = CurrentFolder();
        FolderBox.Text = f;
        if (Directory.Exists(f)) RememberFolder(f);
    }

    private void DefaultFolder_Click(object sender, RoutedEventArgs e)
    {
        FolderBox.Text = DefaultFolder;
        RememberFolder(DefaultFolder);
    }

    private void ShowFolder_Click(object sender, RoutedEventArgs e)
    {
        var f = CurrentFolder();
        try
        {
            Directory.CreateDirectory(f);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{f}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, L.T("Export")); }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var folder = CurrentFolder();
        var name = Sanitize(NameBox.Text.Trim());
        if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0) name = "video";
        string path;
        try
        {
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, name + ".mp4");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("The output folder cannot be used:\n") + ex.Message, L.T("Export"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (File.Exists(path) &&
            MessageBox.Show(this, L.F("\"{0}\" already exists. Overwrite it?", Path.GetFileName(path)), L.T("Export"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int crf = ((Choice)QualityBox.SelectedItem).Value;
        int height = ((Choice)ResolutionBox.SelectedItem).Value;
        int width = height == _project.OutputHeight ? _project.OutputWidth : Even(_project.OutputWidth * (double)height / _project.OutputHeight);
        if (height != _project.OutputHeight) height = Even(height);

        RememberFolder(folder);

        SettingsPanel.IsEnabled = false;
        ExportButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        DonePanel.Visibility = OpenFolderButton.Visibility = PlayButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = L.T("Cancel");
        _cts = new CancellationTokenSource();
        _running = true;
        var sw = Stopwatch.StartNew();
        var progress = new Progress<double>(p =>
        {
            RenderProgress.Value = p;
            PercentText.Text = $"{p * 100:0} %";
            if (p > 0.02)
            {
                var remaining = TimeSpan.FromSeconds(sw.Elapsed.TotalSeconds / p * (1 - p));
                ProgressText.Text = L.F("Rendering… about {0:m\\:ss} remaining", remaining);
            }
        });

        try
        {
            await RenderService.RenderAsync(_project, new RenderSettings
            {
                OutputPath = path, Width = width, Height = height, Preset = "medium", Crf = crf, AudioBitrateK = 192,
            }, progress, _cts.Token);

            _exportedPath = path;
            ProgressPanel.Visibility = Visibility.Collapsed;
            DonePanel.Visibility = Visibility.Visible;
            var size = new FileInfo(path).Length / 1024.0 / 1024.0;
            DoneText.Text = L.F("Exported in {0:m\\:ss} – {1} ({2:0.0} MB)", sw.Elapsed, Path.GetFileName(path), size);
            if (_project.Markers.Count > 0)
            {
                // the YouTube chapter list next to the video, ready to paste into the description
                var (list, warning) = Models.ChapterMath.YouTube(_project, Models.TimelineMath.OutputDuration(_project));
                string chaptersFile = Path.ChangeExtension(path, null) + ".chapters.txt";
                try
                {
                    File.WriteAllText(chaptersFile, list);
                    DoneText.Text += L.F("\nChapters are in the video and in {0} (for the YouTube description).", Path.GetFileName(chaptersFile));
                    if (warning != null) DoneText.Text += "\n⚠ " + warning;
                }
                catch (IOException) { }
            }
            OpenFolderButton.Visibility = PlayButton.Visibility = Visibility.Visible;
            CloseButton.Content = L.T("Close");
        }
        catch (OperationCanceledException)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            CloseButton.Content = L.T("Close");
            _running = false;
            Close();
            return;
        }
        catch (Exception ex)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            CloseButton.Content = L.T("Close");
            var details = ex is FfmpegException fe ? fe.Log : ex.ToString();
            MessageBox.Show(this, L.T("The export failed.\n\n") + ex.Message + "\n\n" + Truncate(details, 1500), L.T("Export"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            SettingsPanel.IsEnabled = true;
            ExportButton.IsEnabled = true;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : "…" + s[^max..];

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_running) { _cts?.Cancel(); return; }
        Close();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_exportedPath != null) Process.Start("explorer.exe", $"/select,\"{_exportedPath}\"");
    }

    private void PlayVideo_Click(object sender, RoutedEventArgs e)
    {
        if (_exportedPath != null) Process.Start(new ProcessStartInfo(_exportedPath) { UseShellExecute = true });
    }
}
