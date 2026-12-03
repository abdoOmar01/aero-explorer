using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AeroExplorer.Interop;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly string? _startPath;

    public MainWindow(AppSettings settings, string? startPath, ViewMode? forcedView)
    {
        InitializeComponent();
        _settings = settings;
        _startPath = startPath;

        _vm = new MainViewModel
        {
            ShowHidden = settings.ShowHidden,
            ViewMode = forcedView ?? settings.ViewMode,
        };
        DataContext = _vm;

        RestorePlacement();
        Icon = RenderAppIcon();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += (_, _) => UpdateMaximizedLayout();
        KeyDown += OnWindowKeyDown;
        Closing += OnClosing;
        AddressBar.Submitted += (_, _) => FileList.FocusList();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateMaximizedLayout();
        await _vm.InitializeAsync(_startPath ?? _settings.LastPath);
        FileList.FocusList();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _vm.OwnerHandle = hwnd;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        // Rounded corners on Windows 11 (ignored on Windows 10).
        int preference = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Owner-drawn submenus of the shell context menu (Send to, Open with...) need these messages.
        if (ShellContextMenuService.HandleWindowMessage(msg, wParam, lParam, out IntPtr result))
        {
            handled = true;
            return result;
        }
        return IntPtr.Zero;
    }

    private static ImageSource RenderAppIcon()
    {
        var drawing = (ImageSource)Application.Current.FindResource("IconApp");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawImage(drawing, new Rect(0, 0, 64, 64));
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    // ---- Window chrome -----------------------------------------------------------------------

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void UpdateMaximizedLayout()
    {
        bool maximized = WindowState == WindowState.Maximized;
        // A maximized chromeless window hangs over the screen edges by the resize border.
        RootGrid.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxButton.Content = maximized ? "" : "";
        MaxButton.ToolTip = maximized ? "Restore Down" : "Maximize";
    }

    // ---- Keyboard ----------------------------------------------------------------------------

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;
        bool typing = Keyboard.FocusedElement is TextBoxBase;

        e.Handled = true;
        switch (key)
        {
            case Key.Left when mods == ModifierKeys.Alt:
                Run(_vm.GoBackCommand);
                break;
            case Key.Right when mods == ModifierKeys.Alt:
                Run(_vm.GoForwardCommand);
                break;
            case Key.Up when mods == ModifierKeys.Alt:
                Run(_vm.GoUpCommand);
                break;
            case Key.BrowserBack:
                Run(_vm.GoBackCommand);
                break;
            case Key.BrowserForward:
                Run(_vm.GoForwardCommand);
                break;
            case Key.Back when !typing:
                Run(_vm.GoBackCommand);
                break;
            case Key.F5:
                Run(_vm.RefreshCommand);
                break;
            case Key.L when mods == ModifierKeys.Control:
            case Key.D when mods == ModifierKeys.Alt:
            case Key.F4 when mods == ModifierKeys.None:
                AddressBar.BeginEdit();
                break;
            case Key.F when mods == ModifierKeys.Control:
            case Key.E when mods == ModifierKeys.Control:
            case Key.F3 when mods == ModifierKeys.None:
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.N when mods == (ModifierKeys.Control | ModifierKeys.Shift):
                Run(_vm.NewFolderCommand);
                break;
            case Key.C when mods == ModifierKeys.Control && !typing:
                Run(_vm.CopyCommand);
                break;
            case Key.X when mods == ModifierKeys.Control && !typing:
                Run(_vm.CutCommand);
                break;
            case Key.V when mods == ModifierKeys.Control && !typing:
                Run(_vm.PasteCommand);
                break;
            case Key.Delete when !typing && mods == ModifierKeys.Shift:
                Run(_vm.DeletePermanentlyCommand);
                break;
            case Key.Delete when !typing && mods == ModifierKeys.None:
                Run(_vm.DeleteCommand);
                break;
            case Key.F2 when !typing:
                Run(_vm.RenameCommand);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _vm.SearchText = "";
            FileList.FocusList();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter || e.Key == Key.Down)
        {
            FileList.FocusList();
            e.Handled = true;
        }
    }

    private static void Run(ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    // ---- Settings ----------------------------------------------------------------------------

    private void RestorePlacement()
    {
        Width = Math.Max(MinWidth, _settings.Width);
        Height = Math.Max(MinHeight, _settings.Height);
        SidebarColumn.Width = new GridLength(Math.Clamp(_settings.SidebarWidth, 150, 520));

        if (_settings.Left is double left && _settings.Top is double top &&
            left >= SystemParameters.VirtualScreenLeft - 50 &&
            top >= SystemParameters.VirtualScreenTop - 10 &&
            left + 100 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            top + 50 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (_settings.Maximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.Left = bounds.Left;
        _settings.Top = bounds.Top;
        _settings.Width = bounds.Width;
        _settings.Height = bounds.Height;
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.SidebarWidth = SidebarColumn.ActualWidth;
        _settings.LastPath = string.IsNullOrEmpty(_vm.CurrentPath) ? null : _vm.CurrentPath;
        _settings.ViewMode = _vm.ViewMode;
        _settings.ShowHidden = _vm.ShowHidden;
        _settings.Save();
    }
}
