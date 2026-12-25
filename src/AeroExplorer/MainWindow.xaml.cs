using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AeroExplorer.Interop;
using AeroExplorer.Services;
using System.Windows.Threading;
using AeroExplorer.ViewModels;
using AeroExplorer.Views;

namespace AeroExplorer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<string> _startPaths;

    private readonly bool _adoptedTabs;
    private readonly bool _keepView;

    /// <summary>Too narrow for the labels of the toolbar buttons.</summary>
    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        set => SetValue(IsNarrowProperty, value);
    }

    public static readonly DependencyProperty IsNarrowProperty =
        DependencyProperty.Register(nameof(IsNarrow), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    private bool _openSettingsOnLoad;

    public MainWindow(AppSettings settings, IReadOnlyList<string> startPaths, ViewMode? forcedView)
        : this(settings, startPaths, new MainViewModel(settings)
        {
            ShowHidden = settings.ShowHidden,
            DefaultViewMode = forcedView ?? settings.ViewMode,
            NightTheme = settings.NightTheme,
            GlassEnabled = settings.GlassEnabled,
            GlassAmount = Math.Clamp(settings.GlassAmount, 0, 1),
            GlassBlur = settings.GlassBlur,
        }, adoptedTabs: false)
    {
        _keepView = forcedView != null;
    }

    /// <summary>A window for an existing set of tabs (used when glass is switched on or off).</summary>
    private MainWindow(AppSettings settings, IReadOnlyList<string> startPaths, MainViewModel vm, bool adoptedTabs)
    {
        InitializeComponent();
        _settings = settings;
        _startPaths = startPaths;
        _adoptedTabs = adoptedTabs;
        _vm = vm;
        GlassEffect.PrepareWindow(this, vm.GlassEnabled);

        _vm.LastTabClosed += OnLastTabClosed;
        _vm.PropertyChanged += OnMainVmPropertyChanged;
        _vm.SettingsChanged += OnSettingsChanged;
        Closed += OnWindowClosed;
        DataContext = _vm;

        RestorePlacement();
        FileList.ColumnWidths = settings.ColumnWidths;
        Icon = RenderAppIcon();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += (_, _) => UpdateMaximizedLayout();
        SizeChanged += (_, _) =>
        {
            UpdateMaximizedLayout();
            IsNarrow = ActualWidth < 910;
        };
        _vm.Confirm = question =>
            MessageBox.Show(this, question, "AeroExplorer", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        DpiChanged += (_, _) =>
        {
            UpdateMaximizedLayout();
            UpdateScreenScale();
        };
        KeyDown += OnWindowKeyDown;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        PreviewMouseDown += OnWindowPreviewMouseDown;
        Activated += OnActivated;
        _deviceTimer.Tick += (_, _) =>
        {
            _deviceTimer.Stop();
            _vm.OnDrivesChanged();
        };
        TabStrip.PreviewMouseDown += OnTabStripMouseDown;
        InitializeTabDrag();
        TabStrip.AllowDrop = true;
        TabStrip.DragEnter += OnTabDragOver;
        TabStrip.DragOver += OnTabDragOver;
        TabStrip.DragLeave += (_, _) => SetDragOverTab(null);
        TabStrip.Drop += OnTabDrop;
        _tabHoverTimer.Tick += (_, _) =>
        {
            // Hovering a tab while dragging files switches to it, so they can be dropped inside.
            _tabHoverTimer.Stop();
            if (_dragOverTab != null) _vm.SelectedTab = _dragOverTab;
        };
        Closing += OnClosing;
        AddressBar.Submitted += (_, _) => FileList.FocusList();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateMaximizedLayout();
        if (_openSettingsOnLoad) SettingsPopup.IsOpen = true;
        if (_adoptedTabs)
        {
            FileList.FocusList();
            return;
        }
        // Folders on the command line open on their own; otherwise the last session's tabs come back.
        bool fromCommandLine = _startPaths.Count > 0;
        var paths = new List<string?>();
        if (fromCommandLine) paths.AddRange(_startPaths);
        else if (_settings.TabPaths is { Count: > 0 } saved) paths.AddRange(saved);
        else paths.Add(_settings.LastPath);
        await _vm.InitializeAsync(paths, fromCommandLine ? 0 : _settings.SelectedTabIndex, _keepView);
        FileList.FocusList();
        _ = NewFileTemplates.LoadAsync(); // ready by the time the New menu is opened
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        _vm.OwnerHandle = hwnd;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        _ejection = new DriveEjection(hwnd);
        _ejection.Leaving += root => _vm.OnDriveLeaving(root, leaving: true);
        _ejection.Stayed += root => _vm.OnDriveLeaving(root, leaving: false);
        _vm.Watching += _ejection.Include;
        foreach (var tab in _vm.Tabs) _ejection.Include(tab.CurrentPath);

        // Rounded corners on Windows 11 (ignored on Windows 10).
        int preference = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        ApplyGlass();
        UpdateScreenScale();
    }

    private void UpdateScreenScale() => _vm.ScreenScale = VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void ApplyGlass() => GlassEffect.Apply(this, Backdrop, _vm.GlassAmount, _vm.GlassBlur);

    private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.NightTheme):
                NightTheme.Apply(_vm.NightTheme);
                ApplyGlass(); // it fades copies of the theme's brushes
                break;
            case nameof(MainViewModel.GlassEnabled) when GlassEffect.NeedsReopen(this, _vm.GlassEnabled) && FileOperationService.IsBusy:
                // The operation's progress and question windows belong to this window.
                _vm.ShowError("Glass can be switched once the current file operation has finished.");
                Dispatcher.BeginInvoke(() => _vm.GlassEnabled = AllowsTransparency);
                break;
            case nameof(MainViewModel.GlassEnabled) when GlassEffect.NeedsReopen(this, _vm.GlassEnabled):
                // Let the switch finish its click before the window is replaced.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, ReopenWindow);
                break;
            case nameof(MainViewModel.GlassAmount) or nameof(MainViewModel.GlassBlur):
                ApplyGlass();
                break;
        }
    }

    /// <summary>
    /// A window can only be made see-through (or opaque again) when it's created, so glass on/off
    /// opens a new window in the same place with the same tabs, and closes this one.
    /// </summary>
    private void ReopenWindow()
    {
        if (!IsLoaded || !GlassEffect.NeedsReopen(this, _vm.GlassEnabled)) return;
        SaveSettings();
        var next = new MainWindow(_settings, [], _vm, adoptedTabs: true) { _openSettingsOnLoad = true };
        Application.Current.MainWindow = next;
        next.Show();
        next.Activate();
        _handedOver = true;
        Close();
    }

    private bool _handedOver;

    private void OnLastTabClosed(object? sender, EventArgs e) => Close();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        // The tabs live on in the new window (or the app is exiting): let go of them.
        _vm.LastTabClosed -= OnLastTabClosed;
        _vm.PropertyChanged -= OnMainVmPropertyChanged;
        _vm.SettingsChanged -= OnSettingsChanged;
        _deviceTimer.Stop();
        if (_ejection != null)
        {
            _vm.Watching -= _ejection.Include;
            _ejection.Dispose();
        }
        DataContext = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Maximized, the window fills exactly the work area (instead of hanging over the screen
        // edges, which Windows does for framed windows), the same with and without glass.
        if (msg == NativeMethods.WM_GETMINMAXINFO)
            GlassEffect.FitMaximizedToWorkArea(hwnd, lParam);

        if (msg == NativeMethods.WM_DEVICECHANGE) _ejection?.OnDeviceChange((int)wParam, lParam);

        // Windows sends several of these for one drive, before the drive is quite ready.
        if (msg == NativeMethods.WM_DEVICECHANGE && (int)wParam is NativeMethods.DBT_DEVICEARRIVAL or NativeMethods.DBT_DEVICEREMOVECOMPLETE)
        {
            _deviceTimer.Stop();
            _deviceTimer.Start();
        }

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
        // Keep the content inside the screen if Windows lets the maximized window hang over its
        // edges, so both appearances line up the same way.
        RootGrid.Margin = maximized ? GlassEffect.MaximizedOverhang(this) : new Thickness(0);
        // A see-through window has no system shadow, so it gets a thin edge while floating.
        BorderThickness = AllowsTransparency && !maximized ? new Thickness(1) : new Thickness(0);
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
                Run(Tab?.GoBackCommand);
                break;
            case Key.Right when mods == ModifierKeys.Alt:
                Run(Tab?.GoForwardCommand);
                break;
            case Key.Up when mods == ModifierKeys.Alt:
                Run(Tab?.GoUpCommand);
                break;
            case Key.BrowserBack:
                Run(Tab?.GoBackCommand);
                break;
            case Key.BrowserForward:
                Run(Tab?.GoForwardCommand);
                break;
            case Key.Back when !typing:
                Run(Tab?.GoBackCommand);
                break;
            case Key.F5:
                Run(Tab?.RefreshCommand);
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
            case Key.H when mods == ModifierKeys.Control:
                _vm.ShowHidden = !_vm.ShowHidden;
                break;
            case Key.N when mods == (ModifierKeys.Control | ModifierKeys.Shift):
                Run(Tab?.NewFolderCommand);
                break;
            case Key.C when mods == ModifierKeys.Control && !typing:
                Run(Tab?.CopyCommand);
                break;
            case Key.X when mods == ModifierKeys.Control && !typing:
                Run(Tab?.CutCommand);
                break;
            case Key.V when mods == ModifierKeys.Control && !typing:
                Run(Tab?.PasteCommand);
                break;
            case Key.Z when mods == ModifierKeys.Control && !typing:
                Run(_vm.UndoCommand);
                break;
            case Key.Delete when !typing && mods == ModifierKeys.Shift:
                Run(Tab?.DeletePermanentlyCommand);
                break;
            case Key.Delete when !typing && mods == ModifierKeys.None:
                Run(Tab?.DeleteCommand);
                break;
            case Key.F2 when !typing:
                Run(Tab?.RenameCommand);
                break;
            case Key.Enter when mods == ModifierKeys.Alt && !typing && Tab is { } tab:
                tab.ShowProperties(tab.SelectedItems.Count > 0 ? tab.SelectedItems.Select(i => i.FullPath).ToList() : [tab.CurrentPath]);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private DriveEjection? _ejection;
    private long _treeRefreshedAt = Environment.TickCount64;

    /// <summary>Coming back from another program: folders may have been added or removed there.</summary>
    private void OnActivated(object? sender, EventArgs e)
    {
        if (Environment.TickCount64 - _treeRefreshedAt < 3000) return;
        _treeRefreshedAt = Environment.TickCount64;
        _ = _vm.RefreshTreeAsync(includeDrives: false);
    }

    /// <summary>The back and forward buttons on the side of the mouse.</summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        Run(e.ChangedButton == MouseButton.XButton1 ? Tab?.GoBackCommand : Tab?.GoForwardCommand);
        e.Handled = true;
    }

    private void OnViewClick(object sender, RoutedEventArgs e)
    {
        if (Tab is { } tab) OpenBelow(ContextMenuBuilder.ForView(tab), sender);
    }

    private void OnNewFileClick(object sender, RoutedEventArgs e)
    {
        if (Tab is { } tab) OpenBelow(ContextMenuBuilder.ForNew(tab), sender);
    }

    private static void OpenBelow(ContextMenu menu, object sender)
    {
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Tab != null) Tab.SearchText = "";
            FileList.FocusList();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter || e.Key == Key.Down)
        {
            FileList.FocusList();
            e.Handled = true;
        }
    }

    /// <summary>Ready for the next search.</summary>
    private void OnClearSearchClick(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private TabViewModel? Tab => _vm.SelectedTab;

    private static void Run(ICommand? command)
    {
        if (command != null && command.CanExecute(null)) command.Execute(null);
    }

    /// <summary>Tab shortcuts, in preview so Ctrl+Tab isn't taken for focus navigation first.</summary>
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Alt)) return;

        if (e.Key == Key.Escape && _movingTab != null)
        {
            EndTabDrag(cancel: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && mods.HasFlag(ModifierKeys.Control))
        {
            Run(mods.HasFlag(ModifierKeys.Shift) ? _vm.PreviousTabCommand : _vm.NextTabCommand);
            e.Handled = true;
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T)
        {
            Run(_vm.ReopenTabCommand);
            e.Handled = true;
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is >= Key.D1 and <= Key.D6 && Tab != null)
        {
            // Numbered like in Windows Explorer: 1 is the largest, 6 is Details.
            Tab.ViewMode = ViewModes.All[Key.D6 - e.Key].Mode;
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && e.Key is Key.T or Key.W or (>= Key.D1 and <= Key.D9))
        {
            if (e.Key == Key.T) Run(_vm.NewTabCommand);
            else if (e.Key == Key.W) Run(_vm.CloseTabCommand);
            else _vm.SelectTabAt(e.Key == Key.D9 ? _vm.Tabs.Count - 1 : e.Key - Key.D1);
            e.Handled = true;
        }
    }

    private readonly DispatcherTimer _tabHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private TabViewModel? _dragOverTab;

    private static TabViewModel? TabAt(RoutedEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        while (node != null && node is not ListBoxItem) node = VisualTreeHelper.GetParent(node);
        return (node as ListBoxItem)?.DataContext as TabViewModel;
    }

    private void OnTabDragOver(object sender, DragEventArgs e)
    {
        var tab = TabAt(e);
        SetDragOverTab(tab);
        var effect = FileDrop.Preview(e, tab is { } t && t.CanCreateHere() ? t.CurrentPath : null);
        if (tab != null) tab.IsDropTarget = effect != DragDropEffects.None;
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        var tab = TabAt(e);
        SetDragOverTab(null);
        FileDrop.Drop(_vm, e, tab is { } t && t.CanCreateHere() ? t.CurrentPath : null);
    }

    private void SetDragOverTab(TabViewModel? tab)
    {
        if (_dragOverTab == tab) return;
        if (_dragOverTab != null) _dragOverTab.IsDropTarget = false;
        _dragOverTab = tab;
        _tabHoverTimer.Stop();
        if (tab != null && tab != _vm.SelectedTab) _tabHoverTimer.Start();
    }

    private void OnTabStripMouseDown(object sender, MouseButtonEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        bool onButton = false;
        while (node != null && node is not ListBoxItem)
        {
            onButton |= node is ButtonBase;
            node = VisualTreeHelper.GetParent(node);
        }
        if (node is not ListBoxItem { DataContext: TabViewModel tab }) return;

        if (e.ChangedButton == MouseButton.Middle)
        {
            _vm.CloseTabCommand.Execute(tab);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && !onButton)
        {
            // Tabs don't take keyboard focus (it stays in the file list), and a list item that
            // can't take focus doesn't select itself when clicked, so select it here.
            _vm.SelectedTab = tab;
            BeginTabDrag(tab, panel => e.GetPosition(panel).X);
            e.Handled = true;
        }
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
        if (_handedOver) return;
        SaveSettings();
        if (!FileOperationService.IsBusy) return;

        // Closing now would stop a copy or move halfway, so wait for it.
        e.Cancel = true;
        _vm.ShowError("A file operation is still running. AeroExplorer will close when it finishes.");
        if (_closeWhenIdle) return;
        _closeWhenIdle = true;
        FileOperationService.BecameIdle += CloseNow;
        if (!FileOperationService.IsBusy) CloseNow(); // it finished in the meantime
    }

    private bool _closeWhenIdle;

    private void CloseNow()
    {
        FileOperationService.BecameIdle -= CloseNow;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_closeWhenIdle) return;
            _closeWhenIdle = false;
            Close();
        });
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => SaveSettings();

    private void SaveSettings()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.Left = bounds.Left;
        _settings.Top = bounds.Top;
        _settings.Width = bounds.Width;
        _settings.Height = bounds.Height;
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.SidebarWidth = SidebarColumn.ActualWidth;
        var tabPaths = _vm.Tabs.Select(t => t.SavedPath).OfType<string>().ToList();
        _settings.TabPaths = tabPaths;
        _settings.SelectedTabIndex = Tab != null ? Math.Max(0, _vm.Tabs.IndexOf(Tab)) : 0;
        _settings.LastPath = Tab?.SavedPath;
        _settings.ViewMode = _vm.DefaultViewMode;
        _settings.FolderViews = _vm.FolderViews.ToList();
        _settings.PinnedFolders = _vm.Pins.Custom?.ToList();
        _settings.ColumnWidths = FileList.ColumnWidths;
        _settings.ShowHidden = _vm.ShowHidden;
        _settings.NightTheme = _vm.NightTheme;
        _settings.GlassEnabled = _vm.GlassEnabled;
        _settings.GlassAmount = _vm.GlassAmount;
        _settings.GlassBlur = _vm.GlassBlur;
        _settings.Save();
    }
}
