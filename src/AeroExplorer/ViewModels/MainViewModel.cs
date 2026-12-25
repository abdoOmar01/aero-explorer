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
    [ObservableProperty] private bool nightTheme;
    [ObservableProperty] private bool glassEnabled;
    [ObservableProperty] private double glassAmount = 0.5;
    [ObservableProperty] private bool glassBlur;

    public MainViewModel(AppSettings settings)
    {
        FolderViews = new FolderViewStore(settings.FolderViews);
        Pins = new PinnedFolders(settings.PinnedFolders, () => Locations.QuickAccessFolders().Select(f => f.Path));
        Pins.Changed += () =>
        {
            _ = RefreshPinsAsync();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        };
        _errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _errorTimer.Tick += (_, _) => DismissError();
    }

    /// <summary>The main window's handle, used as owner of shell dialogs and menus.</summary>
    public IntPtr OwnerHandle { get; set; }

    /// <summary>View mode for tabs opened from scratch (the last one the user picked).</summary>
    public ViewMode DefaultViewMode { get; set; } = ViewMode.Details;

    /// <summary>Asks the user a yes-or-no question (the window provides this).</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    public FolderViewStore FolderViews { get; }
    public PinnedFolders Pins { get; }

    /// <summary>Raised when something changed that is worth saving right away.</summary>
    public event EventHandler? SettingsChanged;

    // Shared by all tabs: a few STA threads for shell icons and thumbnails.
    public StaWorkQueue IconQueue { get; } = new("IconLoader", 1);
    public StaWorkQueue ThumbnailQueue { get; } = new("ThumbnailLoader", 2);

    public ThumbnailCache Thumbnails { get; } = new(capacity: 6_500_000); // about 600 large thumbnails at 125% scaling

    /// <summary>Scaling of the screen the window is on, so thumbnails are loaded in real pixels.</summary>
    public double ScreenScale { get; set; } = 1;

    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    public ObservableCollection<TreeNodeViewModel> TreeRoots { get; } = [];

    /// <summary>Raised when the last tab closes, so the window can close too.</summary>
    public event EventHandler? LastTabClosed;

    // ---- Startup -----------------------------------------------------------------------------

    public async Task InitializeAsync(IReadOnlyList<string?> paths, int selectedIndex, bool keepView = false)
    {
        BuildTree();
        if (paths.Count == 0) paths = [null];

        // Only the visible tab loads now; the others load when they're first looked at.
        foreach (var path in paths)
        {
            var tab = AddTab();
            tab.KeepView = keepView;
            tab.SetPending(Locations.FromPath(path) ?? path ?? Locations.ThisPc);
        }
        SelectedTab = Tabs[Math.Clamp(selectedIndex, 0, Tabs.Count - 1)];
        await SelectedTab.EnsureLoadedAsync();
    }

    private TreeNodeViewModel? _quickAccess;
    private TreeNodeViewModel? _thisPc;

    private void BuildTree()
    {
        var quickIcon = Application.Current.TryFindResource("IconQuickAccess") as ImageSource;
        _quickAccess = new TreeNodeViewModel("Quick access", quickIcon, []) { IsExpanded = true };
        _thisPc = new TreeNodeViewModel(Locations.ThisPcName, Locations.ThisPc, Locations.ThisPcIcon, () => ShowHidden) { IsExpanded = true };
        TreeRoots.Add(_quickAccess);
        TreeRoots.Add(_thisPc);
        var (binName, binIcon) = RecycleBin.Describe();
        TreeRoots.Add(TreeNodeViewModel.ForRecycleBin(binName, binIcon));
        _ = RefreshPinsAsync();
    }

    private int _pinsVersion;

    /// <summary>Shows the pinned folders that exist right now (one on an unplugged drive comes back with it).</summary>
    private async Task RefreshPinsAsync()
    {
        if (_quickAccess == null) return;
        int version = ++_pinsVersion;
        var paths = Pins.Paths;
        var found = await Task.Run(() => paths.AsParallel().AsOrdered().Where(Directory.Exists)
            .Select(p => (Name: ShellIconService.GetDisplayName(p) ?? Locations.DisplayNameOf(p), Path: p, Icon: TabViewModel.IconForLocation(p)))
            .ToList());
        if (version != _pinsVersion) return;

        var known = _quickAccess.Children.ToDictionary(c => c.Path!, StringComparer.OrdinalIgnoreCase);
        TreeNodeViewModel.Sync(_quickAccess.Children, found.Select(f => known.TryGetValue(f.Path, out var node)
            ? node
            : new TreeNodeViewModel(f.Name, f.Path, f.Icon, () => ShowHidden) { IsPinned = true }).ToList());
    }

    /// <summary>Catches up with folders made, renamed or deleted elsewhere.</summary>
    public async Task RefreshTreeAsync(bool includeDrives)
    {
        foreach (var root in TreeRoots.ToList()) await root.RefreshAsync(includeDrives);
    }

    /// <summary>Updates one folder in the tree, wherever it is shown.</summary>
    public void RefreshTreeFolder(string path)
    {
        foreach (var node in TreeRoots.SelectMany(r => r.Loaded()).Where(n => n.Path != null && Locations.Same(n.Path, path)).ToList())
            _ = node.RefreshAsync();
    }

    /// <summary>Raised with a folder's path when a tab starts watching it for changes.</summary>
    public event Action<string>? Watching;

    public void OnWatching(string path) => Watching?.Invoke(path);

    /// <summary>A drive is about to be ejected (or isn't after all): tabs on it stop (or resume) watching their folder.</summary>
    public void OnDriveLeaving(string root, bool leaving)
    {
        foreach (var tab in Tabs.Where(t => t.CurrentPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
        {
            if (leaving) tab.PauseWatching();
            else tab.ResumeWatching();
        }
    }

    /// <summary>A drive was plugged in or removed, or changed its disc.</summary>
    public void OnDrivesChanged()
    {
        _ = _thisPc?.RefreshAsync();
        _ = RefreshPinsAsync();
        // Tabs on a drive that's gone move to the nearest place that still exists.
        foreach (var tab in Tabs.ToList()) _ = tab.RefreshCommand.ExecuteAsync(null);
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
        if (tab.SavedPath is { } closed) _closedTabs.Add((closed, index));
        if (_closedTabs.Count > 50) _closedTabs.RemoveAt(0);
        tab.Close();

        if (tab == SelectedTab) SelectedTab = Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1];
        Tabs.RemoveAt(index);
        foreach (var other in Tabs.Where(t => t.OpenedInBackgroundFrom == tab)) other.OpenedInBackgroundFrom = null;
    }

    public void DuplicateTab(TabViewModel tab)
    {
        var copy = AddTab(Tabs.IndexOf(tab) + 1);
        copy.SetPending(tab.SavedPath ?? Locations.ThisPc);
        SelectedTab = copy; // which loads it
    }

    public void CloseOtherTabs(TabViewModel keep) => CloseTabs(keep, Tabs.Where(t => t != keep));

    public void CloseTabsToTheRight(TabViewModel keep) => CloseTabs(keep, Tabs.Skip(Tabs.IndexOf(keep) + 1));

    private void CloseTabs(TabViewModel keep, IEnumerable<TabViewModel> tabs)
    {
        var closing = tabs.ToList();
        // Selected first, so tabs that never loaded aren't loaded just to be closed.
        if (SelectedTab != null && closing.Contains(SelectedTab)) SelectedTab = keep;
        // From the right: reopening them then puts each back where it was.
        for (int i = closing.Count - 1; i >= 0; i--) CloseTab(closing[i]);
    }

    private readonly List<(string Path, int Index)> _closedTabs = [];

    public bool CanReopenTab => _closedTabs.Count > 0;

    [RelayCommand]
    private void ReopenTab()
    {
        if (_closedTabs.Count == 0) return;
        var (path, index) = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        var tab = AddTab(Math.Min(index, Tabs.Count));
        tab.SetPending(path);
        SelectedTab = tab; // which loads it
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
        _ = RefreshTreeAsync(includeDrives: false);
    }

    // ---- File transfers (paste, drag and drop) ------------------------------------------------

    /// <summary>Copies or moves files into a folder with the shell's progress and conflict dialogs.</summary>
    /// <returns>False if nothing was done or the user cancelled.</returns>
    public async Task<bool> TransferAsync(IReadOnlyList<string> files, string destination, bool move)
    {
        if (files.Count == 0 || destination == Locations.ThisPc) return false;
        var shown = SelectedTab;
        var selection = shown?.SelectedItems;
        FileOperationResult? result = null;
        try
        {
            if (move)
            {
                // Moving into the folder they're already in does nothing, like Explorer.
                var toMove = files.Where(f => !Locations.Same(Path.GetDirectoryName(f), destination)).ToList();
                if (toMove.Count > 0) result = await FileOperationService.MoveAsync(OwnerHandle, toMove, destination);
            }
            else
            {
                // Copying into the same folder makes "name - Copy" instead of asking to replace.
                bool sameFolder = files.Any(f => Locations.Same(Path.GetDirectoryName(f), destination));
                result = await FileOperationService.CopyAsync(OwnerHandle, files, destination, renameOnCollision: sameFolder);
            }
        }
        catch (Exception ex)
        {
            ShowError((move ? "Move" : "Copy") + " failed: " + ex.Message);
        }

        if (result != null) RecordForUndo(move ? FileChangeKind.Move : FileChangeKind.Copy, result);
        await RefreshFoldersAsync(files.Select(f => Path.GetDirectoryName(f)).OfType<string>().Append(destination));

        // Select what arrived, unless the user has moved on to something else.
        if (result is { Changes.Count: > 0 } && shown != null && SelectedTab == shown && Locations.Same(shown.CurrentPath, destination) &&
            (shown.SelectedItems.Count == 0 || ReferenceEquals(shown.SelectedItems, selection)))
            shown.SelectPaths(result.Changes.Select(c => c.After));
        return result is { Completed: true };
    }

    /// <summary>The watchers catch up on their own; this makes a result show without a delay.</summary>
    private async Task RefreshFoldersAsync(IEnumerable<string> folders)
    {
        var distinct = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var folder in distinct) RefreshTreeFolder(folder);
        foreach (var tab in Tabs.Where(t => distinct.Any(f => Locations.Same(f, t.CurrentPath))).ToList())
            await tab.RefreshCommand.ExecuteAsync(null);
    }

    // ---- Undo --------------------------------------------------------------------------------

    private readonly UndoService _undo = new();

    [ObservableProperty] private string undoText = "Undo";

    public void RecordForUndo(FileChangeKind kind, FileOperationResult result) => RecordForUndo(kind, result.Changes);

    public void RecordForUndo(FileChangeKind kind, IReadOnlyList<FileChange> changes)
    {
        _undo.Record(kind, changes);
        UpdateUndo();
    }

    private void UpdateUndo()
    {
        UndoText = _undo.Description;
        UndoCommand.NotifyCanExecuteChanged();
    }

    private bool CanUndo() => _undo.CanUndo;

    /// <summary>Takes back the last rename, move, copy, new item or delete to the Recycle Bin.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        string what = _undo.Description;
        var shown = SelectedTab;
        try
        {
            var undoing = _undo.UndoAsync(OwnerHandle);
            UpdateUndo();
            var (folders, restored, missing) = await undoing;
            await RefreshFoldersAsync(folders);
            if (restored.Count > 0 && SelectedTab == shown) shown?.SelectPaths(restored);
            if (missing > 0)
                ShowError($"{what}: {(missing == 1 ? "1 item is" : $"{missing:N0} items are")} no longer where {(missing == 1 ? "it was" : "they were")} left, so not everything could be undone.");
        }
        catch (Exception ex)
        {
            ShowError(what + " failed: " + ex.Message);
        }
        UpdateUndo();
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
