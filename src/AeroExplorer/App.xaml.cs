using System.Windows;
using System.Windows.Threading;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer;

public partial class App : Application
{
    /// <summary>
    /// Usage: AeroExplorer.exe [folder] [--view details|icons]
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        string? startPath = null;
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
                startPath = arg;
            }
        }

        var window = new MainWindow(AppSettings.Load(), startPath, view);
        MainWindow = window;
        window.Show();
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "AeroExplorer", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
