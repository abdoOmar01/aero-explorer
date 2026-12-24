using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroExplorer.ViewModels;

/// <summary>A node of the navigation tree. Children load the first time it is expanded.</summary>
public partial class TreeNodeViewModel : ObservableObject
{
    private readonly Func<bool>? _showHidden;
    private bool _loaded;
    private int _loadVersion;

    [ObservableProperty] private string name = "";
    [ObservableProperty] private ImageSource? icon;
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isSelected;
    [ObservableProperty] private bool isDropTarget;
    [ObservableProperty] private ObservableCollection<TreeNodeViewModel> children = [];

    /// <summary>A folder or drive (or This PC) whose subfolders load on demand.</summary>
    public TreeNodeViewModel(string name, string path, ImageSource? icon, Func<bool> showHidden)
    {
        Name = name;
        Path = path;
        Icon = icon;
        _showHidden = showHidden;
        Children.Add(new TreeNodeViewModel("Loading…"));
    }

    /// <summary>A heading like "Quick access" whose children are added by the caller.</summary>
    public TreeNodeViewModel(string name, ImageSource? icon, IEnumerable<TreeNodeViewModel> children)
    {
        Name = name;
        Icon = icon;
        IsGroup = true;
        _loaded = true;
        Children = new ObservableCollection<TreeNodeViewModel>(children);
    }

    /// <summary>The Recycle Bin: no folder to show here, Windows Explorer opens it.</summary>
    public static TreeNodeViewModel ForRecycleBin(string name, ImageSource? icon) =>
        new(name, icon, []) { IsGroup = false, IsRecycleBin = true };

    private TreeNodeViewModel(string placeholderText)
    {
        Name = placeholderText;
        IsPlaceholder = true;
        _loaded = true;
    }

    public string? Path { get; }
    public bool IsGroup { get; private init; }
    public bool IsRecycleBin { get; private init; }

    /// <summary>One of the folders directly under Quick access.</summary>
    public bool IsPinned { get; init; }

    public bool IsPlaceholder { get; }
    public bool IsNavigable => Path != null;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_loaded) _ = LoadChildrenAsync();
    }

    private async Task LoadChildrenAsync()
    {
        _loaded = true;
        int version = ++_loadVersion;
        string path = Path!;
        bool showHidden = _showHidden?.Invoke() ?? false;

        List<(string Name, string Path, ImageSource? Icon)> found;
        try
        {
            found = await Task.Run(() =>
            {
                if (path == Locations.ThisPc)
                    return FileSystemService.EnumerateDrives().Select(d => (d.Name, d.FullPath, d.Icon)).ToList();
                return FileSystemService.GetSubfolders(path, showHidden)
                    .Select(dir => (System.IO.Path.GetFileName(dir), dir, (ImageSource?)FolderIcons.Get(dir)))
                    .ToList();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }

        if (version != _loadVersion) return; // a newer refresh is on its way

        var known = new Dictionary<string, TreeNodeViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in Children) if (child.Path != null) known[child.Path] = child;

        var kept = new List<TreeNodeViewModel>();
        var wanted = new List<TreeNodeViewModel>(found.Count);
        foreach (var (childName, childPath, childIcon) in found)
        {
            if (known.TryGetValue(childPath, out var child))
            {
                child.Name = childName;
                child.Icon = childIcon;
                kept.Add(child);
            }
            else
            {
                child = new TreeNodeViewModel(childName, childPath, childIcon, _showHidden!);
            }
            wanted.Add(child);
        }

        if (kept.Count == 0 && wanted.Count > 0 || wanted.Count - kept.Count > 100)
        {
            // One collection swap instead of thousands of Add notifications for huge folders.
            Children = new ObservableCollection<TreeNodeViewModel>(wanted);
        }
        else
        {
            // Changed in place, so open folders stay open and the tree doesn't jump.
            Sync(Children, wanted);
        }

        foreach (var child in kept) await child.RefreshAsync();
    }

    internal static void Sync(ObservableCollection<TreeNodeViewModel> target, IReadOnlyList<TreeNodeViewModel> wanted)
    {
        var keep = wanted.ToHashSet();
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        }
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = target.IndexOf(wanted[i]);
            if (at < 0) target.Insert(i, wanted[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    /// <summary>Brings the open part of this branch up to date; closed folders reload when next opened.</summary>
    /// <param name="includeDrives">False leaves the list of drives alone (asking every drive takes time).</param>
    public async Task RefreshAsync(bool includeDrives = true)
    {
        if (Path == null || (Path == Locations.ThisPc && !includeDrives))
        {
            foreach (var child in Children.ToList()) await child.RefreshAsync();
            return;
        }
        if (!_loaded || IsPlaceholder) return;
        if (IsExpanded || Children.Count == 0) await LoadChildrenAsync();
        else _loaded = false;
    }

    /// <summary>This node and everything loaded below it.</summary>
    public IEnumerable<TreeNodeViewModel> Loaded() => Children.SelectMany(c => c.Loaded()).Prepend(this);

    /// <summary>What screen readers call it.</summary>
    public override string ToString() => Name;
}
