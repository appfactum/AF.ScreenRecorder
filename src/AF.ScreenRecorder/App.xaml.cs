using System.Windows;
using System.Windows.Threading;

namespace AF.ScreenRecorder;

public partial class App : Application
{
    /// <summary>File passed on the command line (double-click on an .afdvr project or a video in Explorer).</summary>
    public static string? StartupFile { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupFile = e.Args.FirstOrDefault(a => System.IO.File.Exists(a));
        L.Instance.Language = Services.AppSettings.Current.Language ?? L.DefaultLanguage;
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(L.T("An unexpected error occurred:") + "\n\n" + e.Exception.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
