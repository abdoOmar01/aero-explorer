using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroExplorer.ViewModels;

public enum ViewMode
{
    Details,
    LargeIcons,
}

public enum SortColumn
{
    Name,
    Modified,
    Type,
    Size,
}

/// <summary>One tab: a folder with its own history, listing, selection, sort and view.</summary>
public partial class TabViewModel : ObservableObject
{
    private const int ThumbnailPixelSize = 128;

    private readonly MainViewModel _main;
    private readonly NavigationHistory _history = new();
    private readonly DispatcherTimer _refreshDebounce;

    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;
    private List<FileItemViewModel> _allItems = [];
    // Matches found in subfolders while searching (the current folder's own items are in _allItems).
    private List<FileItemViewModel> _searchResults = [];
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _searchCts;
    private bool _searchCapped;
    private IReadOnlyList<FileItemViewModel> _selectedItems = [];
    private bool _closed;

    [ObservableProperty] private ObservableCollection<FileItemViewModel> items = [];
    [ObservableProperty] private string currentPath = "";
    [ObservableProperty] private string currentName = "";
    [ObservableProperty] private ImageSource? currentIcon;
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private bool isEmpty;
    [ObservableProperty] private string emptyText = "";
    [ObservableProperty] private string itemCountText = "";
    [ObservableProperty] private string selectionText = "";
    [ObservableProperty] private ViewMode viewMode = ViewMode.Details;
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private SortColumn sortColumn = SortColumn.Name;
    [ObservableProperty] private bool sortAscending = true;
    [ObservableProperty] private bool isSelected;
    [ObservableProperty] private bool isDropTarget;

    /// <summary>True while the search box has text in a folder: results include subfolders.</summary>
    [ObservableProperty] private bool isDeepSearch;
    [ObservableProperty] private bool isSearching;
    [ObservableProperty] private string searchStatusText = "";

    public TabViewModel(MainViewModel main, ViewMode viewMode)
    {
        _main = main;
        ViewMode = viewMode;
        _refreshDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _refreshDebounce.Tick += (_, _) => OnRefreshDebounceTick();
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _ = RunDeepSearchAsync();
        };
    }

    /// <summary>Every item the tab currently holds: the folder's own and those found by search.</summary>
    private IEnumerable<FileItemViewModel> AllItems => _allItems.Concat(_searchResults);

    public MainViewModel Main => _main;

    /// <summary>Set while this tab sits unvisited next to the tab that opened it (keeps new background tabs in order).</summary>
    public TabViewModel? OpenedInBackgroundFrom { get; set; }
    public IntPtr OwnerHandle => _main.OwnerHandle;
    private bool ShowHidden => _main.ShowHidden;

    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = [];

    public bool IsThisPc => CurrentPath == Locations.ThisPc;
    public string SearchPlaceholder => $"Search {CurrentName}";

    /// <summary>Asks the view to select these items (and optionally start renaming the first).</summary>
    public event Action<IReadOnlyList<FileItemViewModel>, bool>? SelectRequested;

    public IReadOnlyList<FileItemViewModel> SelectedItems
    {
        get => _selectedItems;
        set
        {
            _selectedItems = value;
            UpdateSelectionText();
            CopyCommand.NotifyCanExecuteChanged();
            CutCommand.NotifyCanExecuteChanged();
            DeleteCommand.NotifyCanExecuteChanged();
            DeletePermanentlyCommand.NotifyCanExecuteChanged();
            RenameCommand.NotifyCanExecuteChanged();
        }
    }

    // ---- Navigation --------------------------------------------------------------------------

    public Task NavigateAsync(string path) => NavigateCoreAsync(path, HistoryMode.New, null);

    /// <summary>Opens the folder an item (say, a search result) is in, with the item selected.</summary>
    public Task OpenItemLocationAsync(FileItemViewModel item) =>
        NavigateCoreAsync(Path.GetDirectoryName(item.FullPath) ?? CurrentPath, HistoryMode.New, item.FullPath);

    /// <summary>Opens a start location, falling back to This PC if it is gone.</summary>
    public async Task OpenStartAsync(string? path)
    {
        if (path != null && await NavigateCoreAsync(path, HistoryMode.New, null)) return;
        await NavigateCoreAsync(Locations.ThisPc, HistoryMode.New, null);
    }

    /// <summary>Address-bar input: a folder navigates, a file opens.</summary>
    public async Task NavigateFromAddressBarAsync(string input)
    {
        string? path = Locations.Resolve(input);
        if (path != null && path != Locations.ThisPc && File.Exists(path))
        {
            LaunchFile(path);
            return;
        }
        if (path == null)
        {
            ShowError($"Windows can't find '{input}'. Check the spelling and try again.");
            return;
        }
        await NavigateCoreAsync(path, HistoryMode.New, null);
    }

    private async Task<bool> NavigateCoreAsync(string input, HistoryMode mode, string? selectPath)
    {
        string? path = Locations.Resolve(input);
        if (path == null)
        {
            ShowError($"Windows can't find '{input}'. Check the spelling and try again.");
            return false;
        }

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IsLoading = true;

        List<FileEntry> entries;
        try
        {
            entries = await FileSystemService.EnumerateAsync(path, ShowHidden, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            if (cts == _loadCts)
            {
                IsLoading = false;
                ShowError(ex is UnauthorizedAccessException
                    ? $"You don't have permission to open '{Locations.DisplayNameOf(path)}'."
                    : ex.Message);
            }
            return false;
        }

        if (cts != _loadCts || _closed) return false; // A newer navigation won, or the tab closed.
        IsLoading = false;

        _history.Commit(path, mode);
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();

        // Leave the old folder: its queued icon work is skipped from now on.
        foreach (var old in _allItems) old.Detach();
        ClearDeepSearch();

        CurrentPath = path;
        CurrentName = Locations.DisplayNameOf(path);
        CurrentIcon = IconForLocation(path);
        OnPropertyChanged(nameof(IsThisPc));
        OnPropertyChanged(nameof(SearchPlaceholder));
        UpdateBreadcrumbs();
        StartWatcher(path);
        GoUpCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();

        _allItems = entries.Select(CreateItem).ToList();
        _selectedItems = [];
        if (SearchText.Length > 0)
            SearchText = ""; // also re-applies the view
        else
            ApplyView(incremental: false);

        if (selectPath != null)
        {
            var match = Items.FirstOrDefault(i => Locations.Same(i.FullPath, selectPath));
            if (match != null) SelectRequested?.Invoke([match], false);
        }
        return true;
    }

    private bool CanGoBack() => _history.CanGoBack;
    private bool CanGoForward() => _history.CanGoForward;
    private bool CanGoUp() => !string.IsNullOrEmpty(CurrentPath) && !IsThisPc;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task GoBackAsync() => NavigateCoreAsync(_history.PeekBack()!, HistoryMode.Back, null);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task GoForwardAsync() => NavigateCoreAsync(_history.PeekForward()!, HistoryMode.Forward, null);

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task GoUpAsync()
    {
        string? parent = Locations.GetParent(CurrentPath);
        if (parent != null) await NavigateCoreAsync(parent, HistoryMode.New, selectPath: CurrentPath);
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        Breadcrumbs.Add(new BreadcrumbSegment(Locations.ThisPcName, Locations.ThisPc));
        if (IsThisPc) return;

        string root = Path.GetPathRoot(CurrentPath) ?? CurrentPath;
        Breadcrumbs.Add(new BreadcrumbSegment(Locations.DisplayNameOf(root), Locations.Normalize(root)));

        string current = root;
        foreach (var part in CurrentPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            Breadcrumbs.Add(new BreadcrumbSegment(part, current));
        }
    }

    /// <summary>Subfolders of a path for the breadcrumb chevron menus.</summary>
    public IReadOnlyList<(string Name, string Path, ImageSource? Icon)> GetSubfolderMenuItems(string path)
    {
        var folders = FileSystemService.GetSubfolders(path, ShowHidden, limit: 400);
        if (path == Locations.ThisPc)
        {
            return folders
                .Select(root => (Locations.DisplayNameOf(root), root, ShellIconService.GetIconForPath(root)))
                .ToList();
        }
        return folders.Select(dir => (Path.GetFileName(dir), dir, (ImageSource?)FolderIcons.Get(dir))).ToList();
    }

    /// <summary>This PC and drives keep their shell icons; folders get the Aero folder.</summary>
    public static ImageSource? IconForLocation(string path)
    {
        if (path == Locations.ThisPc) return Locations.ThisPcIcon;
        if (Locations.Same(Path.GetPathRoot(path), path)) return ShellIconService.GetIconForPath(path);
        return FolderIcons.Get(path);
    }

    // ---- Listing, sorting, filtering ---------------------------------------------------------

    private FileItemViewModel CreateItem(FileEntry entry)
    {
        var item = new FileItemViewModel(entry, this);
        if (!entry.IsDrive && ShellIconService.HasUniqueIcon(entry.FullPath, entry.IsDirectory))
        {
            _main.IconQueue.Enqueue(() =>
            {
                if (item.IsDetached) return;
                var icon = ShellIconService.GetIconForPath(item.FullPath);
                if (icon != null) Dispatch(() => item.Icon = icon);
            });
        }
        return item;
    }

    public void RequestThumbnail(FileItemViewModel item)
    {
        string path = item.FullPath;
        _main.ThumbnailQueue.Enqueue(() =>
        {
            if (item.IsDetached) return;
            var image = ShellIconService.GetThumbnail(path, ThumbnailPixelSize);
            if (image != null) Dispatch(() => item.SetThumbnail(image));
        });
    }

    private static void Dispatch(Action action) =>
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, action);

    partial void OnSearchTextChanged(string value)
    {
        // The current folder filters instantly; subfolders are searched once typing pauses.
        ClearDeepSearch();
        IsDeepSearch = value.Trim().Length > 0 && !IsThisPc && !string.IsNullOrEmpty(CurrentPath);
        if (IsDeepSearch)
        {
            IsSearching = true;
            _searchDebounce.Start();
        }
        UpdateSearchStatus();
        ApplyView(incremental: false, keepSelection: true);
    }

    // ---- Searching subfolders ----------------------------------------------------------------

    private void ClearDeepSearch()
    {
        _searchDebounce.Stop();
        _searchCts?.Cancel();
        _searchCts = null;
        foreach (var item in _searchResults) item.Detach();
        _searchResults = [];
        _searchCapped = false;
        IsSearching = false;
    }

    /// <summary>
    /// Searches the subfolders for the current query. Run again (after a refresh), it updates the
    /// results in place: rows that are still there keep their place and selection.
    /// </summary>
    private async Task RunDeepSearchAsync()
    {
        _searchDebounce.Stop();
        string query = SearchText.Trim();
        string root = CurrentPath;
        if (!IsDeepSearch || query.Length == 0 || _closed) return;

        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        IsSearching = true;
        UpdateSearchStatus();
        UpdateCounts();

        var previous = new Dictionary<string, FileItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _searchResults) previous[item.FullPath] = item;
        var seen = new HashSet<FileItemViewModel>();
        var dispatcher = Application.Current.Dispatcher;

        bool capped = false;
        try
        {
            capped = await FileSearchService.SearchAsync(root, query, ShowHidden,
                batch => dispatcher.BeginInvoke(DispatcherPriority.Background,
                    () => AddSearchBatch(batch, root, cts, previous, seen)),
                cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // The folder went away mid-search; whatever was found stays listed.
        }

        // Let the batches still queued on the dispatcher land first.
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (cts != _searchCts) return;

        var gone = _searchResults.Where(i => !seen.Contains(i)).ToList();
        foreach (var item in gone)
        {
            item.Detach();
            _searchResults.Remove(item);
            Items.Remove(item);
        }
        _searchCapped = capped;
        IsSearching = false;
        UpdateSearchStatus();
        UpdateCounts();
    }

    private void AddSearchBatch(List<FileEntry> batch, string root, CancellationTokenSource cts,
        Dictionary<string, FileItemViewModel> previous, HashSet<FileItemViewModel> seen)
    {
        if (cts != _searchCts || cts.IsCancellationRequested) return;
        var comparer = new FileItemComparer(SortColumn, SortAscending);
        foreach (var entry in batch)
        {
            if (previous.TryGetValue(entry.FullPath, out var existing) && existing.IsDirectory == entry.IsDirectory)
            {
                existing.Update(entry);
                seen.Add(existing);
                continue;
            }
            var item = CreateItem(entry);
            item.FolderText = Path.GetRelativePath(root, Path.GetDirectoryName(entry.FullPath) ?? root);
            _searchResults.Add(item);
            seen.Add(item);
            InsertSorted(item, comparer);
        }
        UpdateCounts();
    }

    /// <summary>Adds a row in its sorted place, so the list never jumps while results stream in.</summary>
    private void InsertSorted(FileItemViewModel item, FileItemComparer comparer)
    {
        int low = 0, high = Items.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (comparer.Compare(Items[mid], item) <= 0) low = mid + 1;
            else high = mid;
        }
        Items.Insert(low, item);
    }

    private void UpdateSearchStatus() =>
        SearchStatusText = IsSearching ? "Searching subfolders…"
            : _searchCapped ? $"Search stopped at {FileSearchService.MaxResults:N0} matches"
            : "";

    public void SortBy(SortColumn column)
    {
        if (SortColumn == column)
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = true;
        }
        ApplyView(incremental: false, keepSelection: true);
    }

    public void SetSort(SortColumn column, bool ascending)
    {
        SortColumn = column;
        SortAscending = ascending;
        ApplyView(incremental: false, keepSelection: true);
    }

    /// <summary>Filters and sorts <see cref="_allItems"/> into <see cref="Items"/>.</summary>
    private void ApplyView(bool incremental, bool keepSelection = false)
    {
        IEnumerable<FileItemViewModel> query = _allItems;
        string filter = SearchText.Trim();
        if (filter.Length > 0)
            query = query.Where(i => i.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                         .Concat(_searchResults);

        var list = query.ToList();
        list.Sort(new FileItemComparer(SortColumn, SortAscending));

        var previouslySelected = keepSelection ? _selectedItems.ToList() : [];
        int changes = incremental ? CountChanges(Items, list) : int.MaxValue;
        if (changes > 300)
        {
            Items = new ObservableCollection<FileItemViewModel>(list);
            var reselect = previouslySelected.Where(list.Contains).ToList();
            if (reselect.Count > 0) SelectRequested?.Invoke(reselect, false);
        }
        else
        {
            SyncCollection(Items, list); // keeps scroll position and selection
        }

        UpdateCounts();
        UpdateSelectionText();
    }

    private void UpdateCounts()
    {
        int count = Items.Count;
        IsEmpty = count == 0;
        EmptyText = IsSearching ? "Searching…"
            : SearchText.Trim().Length > 0 ? "No items match your search."
            : "This folder is empty.";
        ItemCountText = count == 1 ? "1 item" : $"{count:N0} items";
    }

    private static int CountChanges(ObservableCollection<FileItemViewModel> current, List<FileItemViewModel> desired)
    {
        var currentSet = new HashSet<FileItemViewModel>(current);
        int added = desired.Count(i => !currentSet.Contains(i));
        int removed = current.Count - (desired.Count - added);
        return added + removed;
    }

    private static void SyncCollection(ObservableCollection<FileItemViewModel> target, List<FileItemViewModel> desired)
    {
        var desiredSet = new HashSet<FileItemViewModel>(desired);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(target[i])) target.RemoveAt(i);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            int existing = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], desired[i])) { existing = j; break; }
            }
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
    }

    private void UpdateSelectionText()
    {
        var selected = _selectedItems;
        if (selected.Count == 0)
        {
            SelectionText = "";
            return;
        }
        string text = selected.Count == 1 ? "1 item selected" : $"{selected.Count:N0} items selected";
        var files = selected.Where(i => !i.IsDirectory).ToList();
        if (files.Count > 0 && files.Count == selected.Count)
            text += "    " + Formatting.HumanSize(files.Sum(f => f.Size));
        SelectionText = text;
    }

    // ---- Refresh & folder watching -----------------------------------------------------------

    [RelayCommand]
    private async Task RefreshAsync()
    {
        string path = CurrentPath;
        if (string.IsNullOrEmpty(path) || _closed) return;

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        List<FileEntry> entries;
        try
        {
            entries = await FileSystemService.EnumerateAsync(path, ShowHidden, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            // The folder we were showing is gone: fall back to the closest parent that still exists.
            if (cts == _loadCts) await NavigateToNearestExistingAsync(path);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            if (cts == _loadCts) ShowError(ex.Message);
            return;
        }
        if (cts != _loadCts || _closed || !Locations.Same(path, CurrentPath)) return;

        // Merge into the existing items so rows, scroll position and selection survive.
        var existing = new Dictionary<string, FileItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allItems) existing[item.FullPath] = item;

        var merged = new List<FileItemViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            if (existing.Remove(entry.FullPath, out var item) && item.IsDirectory == entry.IsDirectory)
            {
                item.Update(entry);
                merged.Add(item);
            }
            else
            {
                merged.Add(CreateItem(entry));
            }
        }
        foreach (var gone in existing.Values) gone.Detach();

        _allItems = merged;
        ApplyView(incremental: true, keepSelection: true);
        // Subfolders aren't watched: look again, so the results reflect deletes, renames and moves.
        if (IsDeepSearch) await RunDeepSearchAsync();
    }

    private async Task NavigateToNearestExistingAsync(string path)
    {
        string? candidate = Locations.GetParent(path);
        while (candidate != null && candidate != Locations.ThisPc && !Directory.Exists(candidate))
            candidate = Locations.GetParent(candidate);
        await NavigateCoreAsync(candidate ?? Locations.ThisPc, HistoryMode.New, null);
    }

    private void StartWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        _refreshDebounce.Stop();
        if (path == Locations.ThisPc) return;

        try
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                               NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            watcher.Created += OnWatcherEvent;
            watcher.Deleted += OnWatcherEvent;
            watcher.Changed += OnWatcherEvent;
            watcher.Renamed += OnWatcherEvent;
            watcher.Error += (_, _) => ScheduleRefresh(watcher);
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch
        {
            // Some locations (certain network shares) can't be watched; F5 still works.
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e) => ScheduleRefresh(sender);

    private void ScheduleRefresh(object watcher) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(watcher, _watcher)) return;
            _refreshDebounce.Stop();
            _refreshDebounce.Start();
        });

    private void OnRefreshDebounceTick()
    {
        // Don't yank the list out from under an in-place rename; try again shortly.
        if (AllItems.Any(i => i.IsEditing)) return;
        _refreshDebounce.Stop();
        _ = RefreshAsync();
    }

    /// <summary>Stops watching and loading once the tab is closed.</summary>
    public void Close()
    {
        _closed = true;
        _loadCts?.Cancel();
        _refreshDebounce.Stop();
        _watcher?.Dispose();
        _watcher = null;
        foreach (var item in _allItems) item.Detach();
        ClearDeepSearch();
    }

    // ---- Opening -----------------------------------------------------------------------------

    public async Task OpenAsync(FileItemViewModel item)
    {
        if (item.IsDirectory)
            await NavigateCoreAsync(item.FullPath, HistoryMode.New, null);
        else
            LaunchFile(item.FullPath);
    }

    public void OpenSelected()
    {
        var selected = _selectedItems.ToList();
        if (selected.Count == 0) return;
        var folder = selected.FirstOrDefault(i => i.IsDirectory);
        if (selected.Count == 1 || folder == null)
        {
            foreach (var item in selected.Where(i => !i.IsDirectory)) LaunchFile(item.FullPath);
            if (folder != null) _ = OpenAsync(folder);
        }
        else
        {
            _ = OpenAsync(folder);
        }
    }

    /// <summary>Opens every selected folder in its own background tab.</summary>
    public void OpenSelectedFoldersInNewTabs()
    {
        foreach (var folder in _selectedItems.Where(i => i.IsDirectory).ToList())
            _main.OpenTab(folder.FullPath, activate: false);
    }

    public void LaunchFile(string path, string? verb = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                Verb = verb ?? "",
                WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155 && verb == null) // no app associated
        {
            LaunchFile(path, "openas");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // user cancelled (e.g. UAC)
        {
        }
        catch (Exception ex)
        {
            ShowError($"Couldn't open '{Path.GetFileName(path)}': {ex.Message}");
        }
    }

    // ---- Clipboard & file operations ---------------------------------------------------------

    private bool HasFileSelection() => _selectedItems.Count > 0 && !IsThisPc;
    private bool CanRename() => _selectedItems.Count == 1 && !IsThisPc && !_selectedItems[0].IsDrive;
    public bool CanCreateHere() => !string.IsNullOrEmpty(CurrentPath) && !IsThisPc;
    public bool CanRenameSelection => CanRename();

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private void Copy() => PutSelectionOnClipboard(cut: false);

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private void Cut() => PutSelectionOnClipboard(cut: true);

    private void PutSelectionOnClipboard(bool cut)
    {
        try
        {
            ClipboardService.SetFiles(_selectedItems.Select(i => i.FullPath), cut);
        }
        catch (Exception ex)
        {
            ShowError("Couldn't use the clipboard: " + ex.Message);
            return;
        }
        _main.MarkCut(cut ? _selectedItems.Select(i => i.FullPath).ToList() : []);
    }

    /// <summary>Fades the items that were just cut (in every tab), un-fades everything else.</summary>
    public void MarkCut(HashSet<string> cutPaths)
    {
        foreach (var item in AllItems) item.IsCut = cutPaths.Contains(item.FullPath);
    }

    [RelayCommand(CanExecute = nameof(CanCreateHere))]
    private Task PasteAsync() => PasteIntoAsync(CurrentPath);

    /// <summary>Pastes the clipboard's files into a folder (the current one, or a selected subfolder).</summary>
    public async Task PasteIntoAsync(string destination)
    {
        var clip = ClipboardService.GetFiles();
        if (clip == null) return;
        var (files, cut) = clip.Value;
        if (await _main.TransferAsync(files, destination, move: cut) && cut) ClipboardService.Clear();
    }

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private Task DeleteAsync() => DeleteSelectionAsync(toRecycleBin: true);

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private Task DeletePermanentlyAsync() => DeleteSelectionAsync(toRecycleBin: false);

    private async Task DeleteSelectionAsync(bool toRecycleBin)
    {
        var targets = _selectedItems.ToList();
        if (targets.Count == 0) return;
        int firstIndex = targets.Select(t => Items.IndexOf(t)).Where(i => i >= 0).DefaultIfEmpty(0).Min();

        try
        {
            await FileOperationService.DeleteAsync(OwnerHandle, targets.Select(t => t.FullPath).ToList(), toRecycleBin);
        }
        catch (Exception ex)
        {
            ShowError("Delete failed: " + ex.Message);
        }
        await RefreshAsync();

        // Like Explorer, keep the cursor where the deleted items were.
        if (Items.Count > 0 && targets.All(t => !Items.Contains(t)))
            SelectRequested?.Invoke([Items[Math.Min(firstIndex, Items.Count - 1)]], false);
    }

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void Rename()
    {
        foreach (var item in AllItems) item.IsEditing = false;
        _selectedItems[0].IsEditing = true;
    }

    public async Task CommitRenameAsync(FileItemViewModel item, string newName)
    {
        if (!item.IsEditing) return;
        item.IsEditing = false;

        newName = newName.Trim();
        if (newName.Length == 0 || newName == item.Name) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowError("A file name can't contain any of these characters:  \\ / : * ? \" < > |");
            return;
        }

        string folder = Path.GetDirectoryName(item.FullPath) ?? CurrentPath;
        string newPath = Path.Combine(folder, newName);
        try
        {
            await FileOperationService.RenameAsync(OwnerHandle, item.FullPath, newName);
        }
        catch (Exception ex)
        {
            ShowError("Rename failed: " + ex.Message);
        }
        await RefreshAsync();

        var renamed = Items.FirstOrDefault(i => Locations.Same(i.FullPath, newPath));
        if (renamed != null) SelectRequested?.Invoke([renamed], false);
    }

    [RelayCommand(CanExecute = nameof(CanCreateHere))]
    private async Task NewFolderAsync()
    {
        string folder = CurrentPath;
        string name = "New folder";
        for (int n = 2; Directory.Exists(Path.Combine(folder, name)) || File.Exists(Path.Combine(folder, name)); n++)
            name = $"New folder ({n})";

        string path = Path.Combine(folder, name);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex)
        {
            ShowError("Couldn't create the folder: " + ex.Message);
            return;
        }

        if (SearchText.Length > 0) SearchText = "";
        await RefreshAsync();
        var created = Items.FirstOrDefault(i => Locations.Same(i.FullPath, path));
        if (created != null) SelectRequested?.Invoke([created], true);
    }

    public void CopySelectionAsPath()
    {
        var paths = _selectedItems.Count > 0 ? _selectedItems.Select(i => i.FullPath) : [CurrentPath];
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, paths.Select(p => $"\"{p}\"")));
        }
        catch (Exception ex)
        {
            ShowError("Couldn't use the clipboard: " + ex.Message);
        }
    }

    // ---- Shell menu & properties -------------------------------------------------------------

    /// <summary>The full Windows context menu ("More options"), for shell extensions.</summary>
    public void ShowShellMenu(bool forSelection, int screenX, int screenY)
    {
        if (OwnerHandle == IntPtr.Zero) return;
        try
        {
            if (forSelection && _selectedItems.Count > 0)
            {
                Action? rename = CanRename() ? () => RenameCommand.Execute(null) : null;
                ShellContextMenuService.ShowForItems(OwnerHandle, _selectedItems.Select(i => i.FullPath).ToList(), screenX, screenY, rename);
            }
            else
            {
                ShellContextMenuService.ShowForBackground(OwnerHandle, IsThisPc ? null : CurrentPath, screenX, screenY, []);
            }
        }
        catch (Exception ex)
        {
            ShowError("Couldn't show the menu: " + ex.Message);
        }
    }

    /// <summary>The Windows context menu, read out so "More options" can show it in Aero style.</summary>
    public ShellMenuSession? OpenShellMenu(bool forSelection, bool extendedVerbs)
    {
        if (OwnerHandle == IntPtr.Zero) return null;
        if (forSelection && _selectedItems.Count > 0)
        {
            Action? rename = CanRename() ? () => RenameCommand.Execute(null) : null;
            return ShellContextMenuService.OpenForItems(OwnerHandle, _selectedItems.Select(i => i.FullPath).ToList(), extendedVerbs, rename);
        }
        return IsThisPc ? null : ShellContextMenuService.OpenForBackground(OwnerHandle, CurrentPath, extendedVerbs);
    }

    public void ShowProperties(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || paths.Any(p => p == Locations.ThisPc)) return;
        try
        {
            // The Aero window; anything it can't show (virtual items) gets the Windows dialog.
            var owner = System.Windows.Application.Current.MainWindow;
            if (Views.PropertiesWindow.Show(owner, OwnerHandle, paths, ShowError)) return;
            ShellContextMenuService.InvokeVerb(OwnerHandle, paths, "properties");
        }
        catch (Exception ex)
        {
            ShowError("Couldn't show properties: " + ex.Message);
        }
    }

    public void ShowError(string message) => _main.ShowError(message);
}

/// <summary>Folders first, then the chosen column; names compare naturally ("2" before "10").</summary>
internal sealed class FileItemComparer(SortColumn column, bool ascending) : IComparer<FileItemViewModel>
{
    public int Compare(FileItemViewModel? x, FileItemViewModel? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x == null) return -1;
        if (y == null) return 1;

        if (x.IsDrive && y.IsDrive) return Directional(string.Compare(x.FullPath, y.FullPath, StringComparison.OrdinalIgnoreCase));
        if (x.IsDirectory != y.IsDirectory) return x.IsDirectory ? -1 : 1;

        int result = column switch
        {
            SortColumn.Modified => x.Modified.CompareTo(y.Modified),
            SortColumn.Type => string.Compare(x.TypeName, y.TypeName, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => x.Size.CompareTo(y.Size),
            _ => 0,
        };
        if (result != 0) return Directional(result);

        int byName = NaturalComparer.Instance.Compare(x.Name, y.Name);
        return column == SortColumn.Name ? Directional(byName) : byName;
    }

    private int Directional(int result) => ascending ? result : -result;
}
