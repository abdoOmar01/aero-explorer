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

    [ObservableProperty] private ImageSource? icon;
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isSelected;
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

    private TreeNodeViewModel(string placeholderText)
    {
        Name = placeholderText;
        IsPlaceholder = true;
        _loaded = true;
    }

    public string Name { get; }
    public string? Path { get; }
    public bool IsGroup { get; }
    public bool IsPlaceholder { get; }
    public bool IsNavigable => Path != null;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_loaded) _ = LoadChildrenAsync();
    }

    private async Task LoadChildrenAsync()
    {
        _loaded = true;
        string path = Path!;
        bool showHidden = _showHidden?.Invoke() ?? false;

        List<(string Name, string Path, ImageSource? Icon)> found;
        try
        {
            found = await Task.Run(() =>
            {
                var folders = FileSystemService.GetSubfolders(path, showHidden);
                if (path == Locations.ThisPc)
                {
                    return folders
                        .Select(root => (ShellIconService.GetDisplayName(root) ?? root, root, ShellIconService.GetIconForPath(root)))
                        .ToList();
                }
                var folderIcon = ShellIconService.GetGenericIcon("", isDirectory: true);
                return folders
                    .Select(dir => (System.IO.Path.GetFileName(dir), dir, folderIcon))
                    .ToList();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }

        // One collection swap instead of thousands of Add notifications for huge folders.
        Children = new ObservableCollection<TreeNodeViewModel>(
            found.Select(f => new TreeNodeViewModel(f.Name, f.Path, f.Icon, _showHidden!)));
    }
}
