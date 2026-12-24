using System.Windows;
using System.Windows.Threading;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer;

public partial class App : Application
{
    /// <summary>
    /// Usage: AeroExplorer.exe [folder ...] [--view details|icons]   (each folder opens in its own tab;
    /// a file opens its folder with the file selected)
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ErrorLog.Write(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Write(args.Exception);
            args.SetObserved();
        };
        FolderIcons.Initialize();

        var startPaths = new List<string>();
        ViewMode? view = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            string arg = e.Args[i];
            if (arg.Equals("--view", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                view = e.Args[++i].StartsWith("icon", StringComparison.OrdinalIgnoreCase) || e.Args[i].StartsWith("large", StringComparison.OrdinalIgnoreCase)
                    ? ViewMode.LargeIcons
                    : ViewMode.Details;
            }
            else if (!arg.StartsWith("--"))
            {
                startPaths.Add(Locations.ResolveArgument(arg, Environment.CurrentDirectory));
            }
        }

        var window = new MainWindow(AppSettings.Load(), startPaths, view);
        MainWindow = window;
        window.Show();
    }

    private static bool _showingError;

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write(e.Exception);
        e.Handled = true;
        if (_showingError) return; // one message at a time, even if the same error keeps coming
        _showingError = true;
        try
        {
            MessageBox.Show(e.Exception.Message, "AeroExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _showingError = false;
        }
    }
}
