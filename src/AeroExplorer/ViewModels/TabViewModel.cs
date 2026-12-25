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

public enum SortColumn
{
    Name,
    Modified,
    Type,
    Size,
}

/// <summary>How a navigation ended.</summary>
public enum NavigationResult
{
    Succeeded,

    /// <summary>The folder doesn't exist (any more).</summary>
    Missing,

    /// <summary>The folder couldn't be opened for another reason.</summary>
    Failed,

    /// <summary>The user went somewhere else, or closed the tab, before it finished.</summary>
    Superseded,
}

/// <summary>One tab: a folder with its own history, listing, selection, sort and view.</summary>
public partial class TabViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly NavigationHistory _history = new();
    private readonly DispatcherTimer _refreshDebounce;

    // Set while a navigation is running. Refreshes have their own, so they can't cancel it.
    private CancellationTokenSource? _navigationCts;
    private CancellationTokenSource? _refreshCts;
    private bool _refreshSkipped;
    private FileSystemWatcher? _watcher;
    private List<FileItemViewModel> _allItems = [];
    // Matches found in subfolders while searching (the current folder's own items are in _allItems).
    private List<FileItemViewModel> _searchResults = [];
    private readonly DispatcherTimer _searchDebounce;
    private CancellationTokenSource? _searchCts;
    private bool _searchCapped;
    private IReadOnlyList<FileItemViewModel> _selectedItems = [];
    private bool _closed;

    // The oldest change the watcher reported that isn't shown yet, and whether one is on its way.
    private long? _firstChangeAt;
    private int _changeQueued;
    private static readonly TimeSpan MaxRefreshDelay = TimeSpan.FromSeconds(2);

    [ObservableProperty] private ObservableCollection<FileItemViewModel> items = [];
    [ObservableProperty] private string currentPath = "";
    [ObservableProperty] private string currentName = "";
    [ObservableProperty] private ImageSource? currentIcon;
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private bool isEmpty;
    [ObservableProperty] private EmptyState empty = EmptyState.For("", isSearching: false, isThisPc: false);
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

    /// <summary>Where a restored tab will go once it's first looked at (null once it has loaded).</summary>
    public string? PendingPath { get; private set; }

    /// <summary>The folder to remember this tab by, whether or not it has loaded yet.</summary>
    public string? SavedPath => CurrentPath.Length > 0 ? CurrentPath : PendingPath;

    /// <summary>Gives the tab a folder without loading it, so restoring many tabs stays quick.</summary>
    public void SetPending(string path)
    {
        PendingPath = path;
        // A drive's proper name and icon come from the shell, which can be slow: that waits for loading.
        string? root = path == Locations.ThisPc ? null : Path.GetPathRoot(path);
        bool isRoot = root != null && Locations.Same(root, path);
        CurrentName = isRoot ? path.TrimEnd('\\') : Locations.DisplayNameOf(path);
        CurrentIcon = isRoot ? null : IconForLocation(path);
    }

    /// <summary>Loads a tab that was only given a folder so far.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (PendingPath is { } path && _navigationCts == null) await OpenStartAsync(path);
    }

    /// <summary>
    /// Opens a start location (for a file: its folder, with the file selected), falling back to
    /// This PC if it is gone.
    /// </summary>
    public async Task OpenStartAsync(string? path)
    {
        if (path != null)
        {
            PendingPath = path;
            var result = await NavigateCoreAsync(path, HistoryMode.New, null, openFileLocation: true);
            if (result is NavigationResult.Succeeded or NavigationResult.Superseded) return;
        }
        await NavigateCoreAsync(Locations.ThisPc, HistoryMode.New, null);
    }

    /// <summary>Address-bar input: a folder navigates, a file opens.</summary>
    public async Task NavigateFromAddressBarAsync(string input)
    {
        string? path = Locations.Resolve(input);
        if (path != null && path != Locations.ThisPc && await Task.Run(() => File.Exists(path)))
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

    private async Task<NavigationResult> NavigateCoreAsync(string input, HistoryMode mode, string? selectPath,
        bool openFileLocation = false)
    {
        string? path = Locations.FromPath(input);
        if (path == null)
        {
            ShowError($"Windows can't find '{input}'. Check the spelling and try again.");
            return NavigationResult.Failed;
        }

        _navigationCts?.Cancel();
        _refreshCts?.Cancel();
        var cts = _navigationCts = new CancellationTokenSource();
        IsLoading = true;

        FolderView? remembered = null;
        List<FileItemViewModel>? loaded = null;
        (string Name, ImageSource? Icon) location = ("", null);
        var sort = (Column: SortColumn.Name, Ascending: true);
        var started = DateTime.UtcNow;
        Exception? error = null;
        try
        {
            if (openFileLocation && path != Locations.ThisPc && await Task.Run(() => File.Exists(path)))
            {
                selectPath = path;
                path = Locations.GetParent(path) ?? path;
            }
            string folder = path;
            remembered = _main.FolderViews.Get(folder);
            if (remembered != null) sort = (remembered.Sort, remembered.Ascending);
            var entries = await FileSystemService.EnumerateAsync(folder, ShowHidden, cts.Token);
            // Sorting and building the rows here keeps large folders from freezing the window.
            (loaded, location) = await Task.Run(() =>
            {
                entries.Sort(new FileRowComparer(sort.Column, sort.Ascending));
                cts.Token.ThrowIfCancellationRequested();
                return (entries.Select(CreateItem).ToList(), ReadLocation(folder));
            }, cts.Token);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        if (cts != _navigationCts || _closed)
        {
            foreach (var unused in loaded ?? []) unused.Detach();
            return NavigationResult.Superseded;
        }
        _navigationCts = null;
        IsLoading = false;

        if (loaded == null)
        {
            // Still in the old folder: catch up on changes that were held back meanwhile.
            if (_refreshSkipped) _ = RefreshAsync();
            if (error is DirectoryNotFoundException)
            {
                // Back and Forward step over folders that are gone, and say so only if none is left.
                if (mode == HistoryMode.New) ShowError(error.Message);
                return NavigationResult.Missing;
            }
            ShowError(error is UnauthorizedAccessException
                ? $"You don't have permission to open '{Locations.DisplayNameOf(path)}'."
                : error!.Message);
            return NavigationResult.Failed;
        }
        PendingPath = null;
        _refreshSkipped = false;

        _history.Commit(path, mode);
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();

        // Leave the old folder: its queued icon work is skipped from now on.
        foreach (var old in _allItems) old.Detach();
        ClearDeepSearch();

        CurrentPath = path;
        CurrentName = location.Name;
        CurrentIcon = location.Icon;
        OnPropertyChanged(nameof(IsThisPc));
        OnPropertyChanged(nameof(SearchPlaceholder));
        UpdateBreadcrumbs();
        _ = StartWatcherAsync(path, started);
        GoUpCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        NewFolderCommand.NotifyCanExecuteChanged();
        CanCreate = CanCreateHere();

        _applyingView = true;
        SortColumn = sort.Column;
        SortAscending = sort.Ascending;
        if (!KeepView) ViewMode = remembered?.View ?? (IsThisPc ? ViewMode.LargeIcons : _main.DefaultViewMode);
        KeepView = false;
        _applyingView = false;
        _allItems = loaded;
        _sortedBy = sort;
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
        return NavigationResult.Succeeded;
    }

    // ---- The view and sort order of each folder ----------------------------------------------

    private bool _applyingView;

    /// <summary>Keeps the view asked for on the command line for the first folder.</summary>
    public bool KeepView { get; set; }

    partial void OnViewModeChanged(ViewMode value)
    {
        foreach (var item in _allItems) item.OnTileSizeChanged();
        if (_applyingView || CurrentPath.Length == 0) return;
        if (!IsThisPc) _main.DefaultViewMode = value; // drives have a look of their own
        RememberView();
    }

    private void RememberView()
    {
        if (CurrentPath.Length > 0) _main.FolderViews.Set(new FolderView(CurrentPath, ViewMode, SortColumn, SortAscending));
    }

    private bool CanGoBack() => _history.CanGoBack;
    private bool CanGoForward() => _history.CanGoForward;
    private bool CanGoUp() => !string.IsNullOrEmpty(CurrentPath) && !IsThisPc;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task GoBackAsync() => StepAsync(HistoryMode.Back);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task GoForwardAsync() => StepAsync(HistoryMode.Forward);

    /// <summary>Goes back or forward to the nearest folder that still exists.</summary>
    private async Task StepAsync(HistoryMode mode)
    {
        while ((mode == HistoryMode.Back ? _history.PeekBack() : _history.PeekForward()) is { } target)
        {
            if (await NavigateCoreAsync(target, mode, null) != NavigationResult.Missing) return;
            _history.DropNext(mode);
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
            if ((mode == HistoryMode.Back ? _history.PeekBack() : _history.PeekForward()) == null)
                ShowError($"'{Locations.DisplayNameOf(target)}' no longer exists.");
        }
    }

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
    public Task<List<(string Name, string Path, ImageSource? Icon)>> GetSubfolderMenuItemsAsync(string path)
    {
        bool showHidden = ShowHidden;
        return Task.Run(() => path == Locations.ThisPc
            ? FileSystemService.EnumerateDrives().Select(d => (d.Name, d.FullPath, d.Icon)).ToList()
            : FileSystemService.GetSubfolders(path, showHidden, limit: 400)
                .Select(dir => (Path.GetFileName(dir), dir, (ImageSource?)FolderIcons.Get(dir))).ToList());
    }

    /// <summary>
    /// A folder's name and icon. Run it in the background: it asks Windows about the drive, which
    /// also makes the drive's name ready for the breadcrumbs.
    /// </summary>
    private static (string Name, ImageSource? Icon) ReadLocation(string path)
    {
        if (path != Locations.ThisPc && Path.GetPathRoot(path) is { Length: > 0 } root) ShellIconService.RefreshDisplayName(root);
        return (Locations.DisplayNameOf(path), IconForLocation(path));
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

    /// <summary>Size thumbnails are needed at in this view, in real pixels.</summary>
    public int ThumbnailSize => (int)Math.Min(Math.Ceiling(ViewModes.Info(ViewMode).ThumbnailSize * _main.ScreenScale), 512);

    public void RequestThumbnail(FileItemViewModel item, int size)
    {
        string path = item.FullPath;
        _main.ThumbnailQueue.Enqueue(() =>
        {
            if (item.IsDetached) return;
            if (!item.IsOnScreen)
            {
                Dispatch(item.CancelThumbnailRequest);
                return;
            }
            var image = ShellIconService.GetThumbnail(path, size);
            if (image != null) Dispatch(() => item.SetThumbnail(image, size));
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

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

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
        var comparer = new FileRowComparer(SortColumn, SortAscending);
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
    private void InsertSorted(FileItemViewModel item, FileRowComparer comparer)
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
        ApplySort();
    }

    public void SetSort(SortColumn column, bool ascending)
    {
        SortColumn = column;
        SortAscending = ascending;
        ApplySort();
    }

    // The order _allItems is in, so it isn't sorted again when that's already the right one.
    private (SortColumn Column, bool Ascending) _sortedBy;

    private const int SortInBackgroundFrom = 3000;

    private async void ApplySort()
    {
        RememberView();
        var items = _allItems;
        var sort = (SortColumn, SortAscending);
        if (items.Count >= SortInBackgroundFrom && _sortedBy != sort)
        {
            try
            {
                var copy = items.ToList();
                var sorted = await Task.Run(() =>
                {
                    copy.Sort(new FileRowComparer(sort.SortColumn, sort.SortAscending));
                    return copy;
                });
                // Another sort, refresh or navigation got there first: that one shows its own result.
                if (sort != (SortColumn, SortAscending) || _closed) return;
                if (ReferenceEquals(items, _allItems))
                {
                    _allItems = sorted;
                    _sortedBy = sort;
                }
            }
            catch (InvalidOperationException)
            {
                // A file changed while sorting; ApplyView sorts again below.
            }
        }
        ApplyView(incremental: false, keepSelection: true);
    }

    /// <summary>Filters and sorts <see cref="_allItems"/> into <see cref="Items"/>.</summary>
    private void ApplyView(bool incremental, bool keepSelection = false)
    {
        if (_sortedBy != (SortColumn, SortAscending))
        {
            _allItems.Sort(new FileRowComparer(SortColumn, SortAscending));
            _sortedBy = (SortColumn, SortAscending);
        }
        IEnumerable<FileItemViewModel> query = _allItems;
        string filter = SearchText.Trim();
        var matcher = new NameMatcher(filter);
        if (filter.Length > 0)
            query = query.Where(i => matcher.IsMatch(i.Name))
                         .Concat(_searchResults);

        var list = query.ToList();
        if (filter.Length > 0 && _searchResults.Count > 0) list.Sort(new FileRowComparer(SortColumn, SortAscending));

        var previouslySelected = keepSelection ? _selectedItems.ToList() : [];
        int changes = incremental ? CountChanges(Items, list) : int.MaxValue;
        if (changes > 300)
        {
            Items = new ObservableCollection<FileItemViewModel>(list);
            if (previouslySelected.Count > 0)
            {
                var listed = new HashSet<FileItemViewModel>(list);
                previouslySelected.RemoveAll(i => !listed.Contains(i));
                if (previouslySelected.Count > 0) SelectRequested?.Invoke(previouslySelected, false);
            }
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
        Empty = EmptyState.For(SearchText, IsSearching, IsThisPc);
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
    private Task RefreshAsync() => RefreshCoreAsync(fromWatcher: false);

    private async Task RefreshCoreAsync(bool fromWatcher)
    {
        string path = CurrentPath;
        if (string.IsNullOrEmpty(path) || _closed) return;
        if (_navigationCts != null)
        {
            _refreshSkipped = true; // about to leave this folder; done later if that doesn't work out
            return;
        }
        _refreshSkipped = false;

        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        var sort = (Column: SortColumn, Ascending: SortAscending);
        List<FileEntry> entries;
        try
        {
            entries = await FileSystemService.EnumerateAsync(path, ShowHidden, cts.Token);
            await Task.Run(() => entries.Sort(new FileRowComparer(sort.Column, sort.Ascending)), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            // The folder we were showing is gone: fall back to the closest parent that still exists.
            if (IsCurrent()) await NavigateToNearestExistingAsync(path);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            if (IsCurrent()) ShowError(ex.Message);
            return;
        }
        if (!IsCurrent()) return;

        bool IsCurrent() => cts == _refreshCts && _navigationCts == null && !_closed && Locations.Same(path, CurrentPath);

        // Merge into the existing items so rows, scroll position and selection survive.
        var existing = new Dictionary<string, FileItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allItems) existing[item.FullPath] = item;

        bool foldersChanged = false;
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
                item?.Detach();
                foldersChanged |= entry.IsDirectory;
                merged.Add(CreateItem(entry));
            }
        }
        foreach (var gone in existing.Values) gone.Detach();
        foldersChanged |= existing.Values.Any(i => i.IsDirectory);
        if (foldersChanged && !IsThisPc) _main.RefreshTreeFolder(path);

        _allItems = merged;
        _sortedBy = sort;
        ApplyView(incremental: true, keepSelection: true);
        // Subfolders aren't watched: look again, so the results reflect deletes, renames and moves.
        // Files changing in this folder don't call for that; subfolders coming and going do.
        if (IsDeepSearch && (!fromWatcher || foldersChanged)) await RunDeepSearchAsync();
    }

    private async Task NavigateToNearestExistingAsync(string path)
    {
        string? candidate = Locations.GetParent(path);
        while (candidate != null && candidate != Locations.ThisPc && !Directory.Exists(candidate))
            candidate = Locations.GetParent(candidate);
        await NavigateCoreAsync(candidate ?? Locations.ThisPc, HistoryMode.New, null);
    }

    /// <param name="listedAt">When the listing on screen was started: later changes still have to show.</param>
    private async Task StartWatcherAsync(string path, DateTime listedAt)
    {
        _watcher?.Dispose();
        _watcher = null;
        _refreshDebounce.Stop();
        _firstChangeAt = null;
        if (path == Locations.ThisPc) return;

        // Opening a network folder for watching can take a while, so that happens in the background.
        var watcher = await Task.Run(() => CreateWatcher(path));
        if (watcher == null) return;
        if (_closed || _watcher != null || CurrentPath != path)
        {
            watcher.Dispose();
            return;
        }
        _watcher = watcher;
        _main.OnWatching(path);
        if (await Task.Run(() => ChangedSince(path, listedAt))) ScheduleRefresh(watcher);
    }

    /// <summary>Lets go of the folder so its drive can be ejected.</summary>
    public void PauseWatching()
    {
        _refreshCts?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
    }

    public void ResumeWatching()
    {
        if (_watcher == null && !_closed && CurrentPath.Length > 0) _ = StartWatcherAsync(CurrentPath, DateTime.UtcNow);
    }

    private FileSystemWatcher? CreateWatcher(string path)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(path)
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
            var created = watcher;
            watcher.Error += (_, _) => ScheduleRefresh(created);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            // Some locations (certain network shares) can't be watched; F5 still works.
            watcher?.Dispose();
            return null;
        }
    }

    private static bool ChangedSince(string path, DateTime time)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(path) >= time;
        }
        catch
        {
            return false;
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e) => ScheduleRefresh(sender);

    private void ScheduleRefresh(object watcher)
    {
        // Thousands of changes can arrive at once; one message to the UI thread covers them all.
        if (Interlocked.Exchange(ref _changeQueued, 1) == 1) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _changeQueued, 0);
            if (!ReferenceEquals(watcher, _watcher)) return;
            _firstChangeAt ??= Environment.TickCount64;
            // Wait for a quiet moment, but not forever: a busy folder still has to update.
            if (_refreshDebounce.IsEnabled && Environment.TickCount64 - _firstChangeAt >= MaxRefreshDelay.TotalMilliseconds) return;
            _refreshDebounce.Stop();
            _refreshDebounce.Start();
        });
    }

    private void OnRefreshDebounceTick()
    {
        // Don't yank the list out from under an in-place rename; try again shortly.
        if (AllItems.Any(i => i.IsEditing)) return;
        _refreshDebounce.Stop();
        _firstChangeAt = null;
        _ = RefreshCoreAsync(fromWatcher: true);
    }

    /// <summary>What screen readers call it.</summary>
    public override string ToString() => CurrentName;

    /// <summary>Stops watching and loading once the tab is closed.</summary>
    public void Close()
    {
        _closed = true;
        _navigationCts?.Cancel();
        _refreshCts?.Cancel();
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
        else if (await ShortcutService.GetTargetFolderAsync(item.FullPath) is { } folder)
            await NavigateCoreAsync(folder, HistoryMode.New, null);
        else
            LaunchFile(item.FullPath);
    }

    public void OpenSelected()
    {
        var selected = _selectedItems.ToList();
        if (selected.Count == 0) return;
        var folder = selected.FirstOrDefault(i => i.IsDirectory);
        if (selected.Count == 1)
            _ = OpenAsync(selected[0]);
        else if (folder != null)
            _ = OpenAsync(folder);
        else if (ConfirmOpening(selected.Count, "files"))
            foreach (var item in selected) LaunchFile(item.FullPath);
    }

    /// <summary>Opening a lot at once is usually a slip, like pressing Enter after Ctrl+A.</summary>
    private bool ConfirmOpening(int count, string what) =>
        count <= 15 || _main.Confirm($"Open {count:N0} {what} at once?");

    /// <summary>Opens every selected folder in its own background tab.</summary>
    public void OpenSelectedFoldersInNewTabs()
    {
        var folders = _selectedItems.Where(i => i.IsDirectory).ToList();
        if (!ConfirmOpening(folders.Count, "tabs")) return;
        foreach (var folder in folders)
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
    /// <summary>Same as <see cref="CanCreateHere"/>, for the toolbar.</summary>
    [ObservableProperty] private bool canCreate;

    /// <summary>Selects the items at these paths, if they're listed.</summary>
    public void SelectPaths(IEnumerable<string> paths, bool rename = false)
    {
        var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var found = Items.Where(i => wanted.Contains(i.FullPath)).ToList();
        if (found.Count > 0) SelectRequested?.Invoke(found, rename);
    }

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
        uint version = ClipboardService.Version;
        var clip = ClipboardService.GetFiles();
        if (clip == null) return;
        var (files, cut) = clip.Value;
        if (await _main.TransferAsync(files, destination, move: cut) && cut) ClipboardService.ClearIfUnchanged(version);
    }

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private Task DeleteAsync() => DeleteSelectionAsync(toRecycleBin: true);

    [RelayCommand(CanExecute = nameof(HasFileSelection))]
    private Task DeletePermanentlyAsync() => DeleteSelectionAsync(toRecycleBin: false);

    private async Task DeleteSelectionAsync(bool toRecycleBin)
    {
        var targets = _selectedItems.ToList();
        if (targets.Count == 0) return;
        string folder = CurrentPath;
        var targetSet = new HashSet<FileItemViewModel>(targets);
        int firstIndex = 0;
        while (firstIndex < Items.Count && !targetSet.Contains(Items[firstIndex])) firstIndex++;
        if (firstIndex == Items.Count) firstIndex = 0;

        try
        {
            var result = await FileOperationService.DeleteAsync(OwnerHandle, targets.Select(t => t.FullPath).ToList(), toRecycleBin);
            _main.RecordForUndo(FileChangeKind.Delete, result);
        }
        catch (Exception ex)
        {
            ShowError("Delete failed: " + ex.Message);
        }
        await RefreshAsync();

        // Like Explorer, keep the cursor where the deleted items were.
        if (Items.Count > 0 && CanMoveSelection(folder, targetSet) && !Items.Any(targetSet.Contains))
            SelectRequested?.Invoke([Items[Math.Min(firstIndex, Items.Count - 1)]], false);
    }

    /// <summary>
    /// Whether an operation that just finished may still change the selection: only if the tab is in
    /// the same folder, and nothing else was selected while it ran.
    /// </summary>
    private bool CanMoveSelection(string folder, IReadOnlySet<FileItemViewModel> affected) =>
        CurrentPath == folder && _navigationCts == null && _selectedItems.All(affected.Contains);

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

        string shown = CurrentPath;
        string newPath = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? CurrentPath, newName);
        try
        {
            _main.RecordForUndo(FileChangeKind.Rename, await FileOperationService.RenameAsync(OwnerHandle, item.FullPath, newName));
        }
        catch (Exception ex)
        {
            ShowError("Rename failed: " + ex.Message);
        }
        await RefreshAsync();
        if (!CanMoveSelection(shown, new HashSet<FileItemViewModel> { item })) return;

        var renamed = Items.FirstOrDefault(i => Locations.Same(i.FullPath, newPath));
        if (renamed != null) SelectRequested?.Invoke([renamed], false);
    }

    [RelayCommand(CanExecute = nameof(CanCreateHere))]
    private Task NewFolderAsync() => CreateAsync("the folder", folder =>
    {
        string path = NewFileTemplate.FreePath(folder, "New folder");
        Directory.CreateDirectory(path);
        return path;
    });

    /// <summary>Creates a file of one of the types in the New menu.</summary>
    public Task NewFileAsync(NewFileTemplate template) => CreateAsync("the file", template.CreateIn);

    /// <summary>Makes a new item in this folder, then selects it with its name ready to be typed.</summary>
    private async Task CreateAsync(string what, Func<string, string> create)
    {
        if (!CanCreateHere()) return;
        string folder = CurrentPath, path;
        try
        {
            path = await Task.Run(() => create(folder));
        }
        catch (Exception ex)
        {
            ShowError($"Couldn't create {what}: {ex.Message}");
            return;
        }
        _main.RecordForUndo(FileChangeKind.New, [new FileChange("", path)]);
        if (CurrentPath != folder) return;

        if (SearchText.Length > 0) SearchText = "";
        await RefreshAsync();
        if (CurrentPath != folder) return;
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
internal sealed class FileRowComparer(SortColumn column, bool ascending) : IComparer<IFileRow>
{
    public int Compare(IFileRow? x, IFileRow? y)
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
