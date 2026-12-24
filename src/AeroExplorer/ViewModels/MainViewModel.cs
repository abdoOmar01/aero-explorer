using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroExplorer.ViewModels;

/// <summary>The window: its tabs, the navigation tree, and settings shared by every tab.</summary>
public partial class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _errorTimer;

    [ObservableProperty] private TabViewModel? selectedTab;
    [ObservableProperty] private bool showHidden;
    [ObservableProperty] private string? errorMessage;
    [ObservableProperty] private bool glassEnabled;
    [ObservableProperty] private double glassAmount = 0.5;
    [ObservableProperty] private bool glassBlur;

    public MainViewModel()
    {
        _errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _errorTimer.Tick += (_, _) => DismissError();
    }

    /// <summary>The main window's handle, used as owner of shell dialogs and menus.</summary>
    public IntPtr OwnerHandle { get; set; }

    /// <summary>View mode for tabs opened from scratch (the last one the user picked).</summary>
    public ViewMode DefaultViewMode { get; set; } = ViewMode.Details;

    // Shared by all tabs: a few STA threads for shell icons and thumbnails.
    public StaWorkQueue IconQueue { get; } = new("IconLoader", 1);
    public StaWorkQueue ThumbnailQueue { get; } = new("ThumbnailLoader", 2);

    public ThumbnailCache Thumbnails { get; } = new(capacity: 600);

    /// <summary>Thumbnail size in real pixels, following the scaling of the screen the window is on.</summary>
    public int ThumbnailPixelSize { get; set; } = 128;

    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<TreeNodeViewModel> TreeRoots { get; } = [];

    /// <summary>Raised when the last tab closes, so the window can close too.</summary>
    public event EventHandler? LastTabClosed;

    // ---- Startup -----------------------------------------------------------------------------

    public async Task InitializeAsync(IReadOnlyList<string?> paths, int selectedIndex)
    {
        BuildTree();
        if (paths.Count == 0) paths = [null];

        // Only the visible tab loads now; the others load when they're first looked at.
        foreach (var path in paths) AddTab().SetPending(Locations.FromPath(path) ?? path ?? Locations.ThisPc);
        SelectedTab = Tabs[Math.Clamp(selectedIndex, 0, Tabs.Count - 1)];
        await SelectedTab.EnsureLoadedAsync();
    }

    private void BuildTree()
    {
        var quickAccess = Locations.QuickAccessFolders()
            .Where(f => Directory.Exists(f.Path))
            .Select(f => new TreeNodeViewModel(
                ShellIconService.GetDisplayName(f.Path) ?? f.Name, f.Path,
                FolderIcons.Get(f.Path), () => ShowHidden));

        var quickIcon = Application.Current.TryFindResource("IconQuickAccess") as ImageSource;
        TreeRoots.Add(new TreeNodeViewModel("Quick access", quickIcon, quickAccess) { IsExpanded = true });
        TreeRoots.Add(new TreeNodeViewModel(Locations.ThisPcName, Locations.ThisPc, Locations.ThisPcIcon, () => ShowHidden) { IsExpanded = true });
    }

    // ---- Tabs --------------------------------------------------------------------------------

    private TabViewModel AddTab(int? index = null)
    {
        var tab = new TabViewModel(this, SelectedTab?.ViewMode ?? DefaultViewMode);
        if (index is int i && i >= 0 && i <= Tabs.Count) Tabs.Insert(i, tab);
        else Tabs.Add(tab);
        return tab;
    }

    /// <summary>Opens a folder in a new tab right after the current one.</summary>
    public TabViewModel OpenTab(string path, bool activate)
    {
        int index = SelectedTab != null ? Tabs.IndexOf(SelectedTab) + 1 : Tabs.Count;
        // Several background tabs opened in a row keep their order.
        while (index < Tabs.Count && Tabs[index].OpenedInBackgroundFrom == SelectedTab && !activate) index++;

        var tab = AddTab(index);
        if (!activate) tab.OpenedInBackgroundFrom = SelectedTab;
        if (activate) SelectedTab = tab;
        _ = tab.OpenStartAsync(path);
        return tab;
    }

    [RelayCommand]
    private void NewTab() => OpenTab(Locations.ThisPc, activate: true);

    [RelayCommand]
    private void CloseTab(TabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab == null) return;

        int index = Tabs.IndexOf(tab);
        if (index < 0) return;

        if (Tabs.Count == 1)
        {
            // The window may have to stay open for a moment (a copy is running), so the tab stays usable.
            LastTabClosed?.Invoke(this, EventArgs.Empty);
            return;
        }
        tab.Close();

        if (tab == SelectedTab) SelectedTab = Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1];
        Tabs.RemoveAt(index);
        foreach (var other in Tabs.Where(t => t.OpenedInBackgroundFrom == tab)) other.OpenedInBackgroundFrom = null;
    }

    [RelayCommand]
    private void NextTab() => CycleTab(+1);

    [RelayCommand]
    private void PreviousTab() => CycleTab(-1);

    private void CycleTab(int step)
    {
        if (SelectedTab == null || Tabs.Count < 2) return;
        int index = (Tabs.IndexOf(SelectedTab) + step + Tabs.Count) % Tabs.Count;
        SelectedTab = Tabs[index];
    }

    public void SelectTabAt(int index)
    {
        if (Tabs.Count == 0) return;
        SelectedTab = Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
    }

    partial void OnSelectedTabChanged(TabViewModel? oldValue, TabViewModel? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null)
        {
            newValue.IsSelected = true;
            newValue.OpenedInBackgroundFrom = null;
            _ = newValue.EnsureLoadedAsync();
        }
    }

    partial void OnShowHiddenChanged(bool value)
    {
        foreach (var tab in Tabs) _ = tab.RefreshCommand.ExecuteAsync(null);
    }

    // ---- File transfers (paste, drag and drop) ------------------------------------------------

    /// <summary>Copies or moves files into a folder with the shell's progress and conflict dialogs.</summary>
    /// <returns>False if nothing was done or the user cancelled.</returns>
    public async Task<bool> TransferAsync(IReadOnlyList<string> files, string destination, bool move)
    {
        if (files.Count == 0 || destination == Locations.ThisPc) return false;
        bool done = false;
        try
        {
            if (move)
            {
                // Moving into the folder they're already in does nothing, like Explorer.
                var toMove = files.Where(f => !Locations.Same(Path.GetDirectoryName(f), destination)).ToList();
                if (toMove.Count > 0) done = await FileOperationService.MoveAsync(OwnerHandle, toMove, destination);
            }
            else
            {
                // Copying into the same folder makes "name - Copy" instead of asking to replace.
                bool sameFolder = files.Any(f => Locations.Same(Path.GetDirectoryName(f), destination));
                done = await FileOperationService.CopyAsync(OwnerHandle, files, destination, renameOnCollision: sameFolder);
            }
        }
        catch (Exception ex)
        {
            ShowError((move ? "Move" : "Copy") + " failed: " + ex.Message);
        }

        // The watchers catch up on their own; refresh now so the result shows without a delay.
        foreach (var tab in Tabs.Where(t => Locations.Same(t.CurrentPath, destination) ||
                                            files.Any(f => Locations.Same(Path.GetDirectoryName(f), t.CurrentPath))))
            await tab.RefreshCommand.ExecuteAsync(null);
        return done;
    }

    public void MarkCut(IReadOnlyCollection<string> cutPaths)
    {
        var set = new HashSet<string>(cutPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var tab in Tabs) tab.MarkCut(set);
    }

    // ---- Errors ------------------------------------------------------------------------------

    public void ShowError(string message)
    {
        ErrorMessage = message;
        _errorTimer.Stop();
        _errorTimer.Start();
    }

    [RelayCommand]
    private void DismissError()
    {
        _errorTimer.Stop();
        ErrorMessage = null;
    }
}
