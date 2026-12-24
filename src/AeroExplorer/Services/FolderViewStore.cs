using AeroExplorer.ViewModels;

namespace AeroExplorer.Services;

/// <summary>The view and sort order the user picked for a folder.</summary>
public sealed record FolderView(string Path, ViewMode View, SortColumn Sort, bool Ascending);

/// <summary>Remembers views for the folders used most recently.</summary>
public sealed class FolderViewStore
{
    public const int MaxFolders = 500;

    // Oldest first; the last one used is at the end.
    private readonly LinkedList<FolderView> _order = new();
    private readonly Dictionary<string, LinkedListNode<FolderView>> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public FolderViewStore(IEnumerable<FolderView>? saved = null)
    {
        foreach (var view in saved ?? [])
        {
            // The settings file can be edited by hand, or come from a newer version.
            if (view is { Path.Length: > 0 } && Enum.IsDefined(view.View) && Enum.IsDefined(view.Sort)) Set(view);
        }
    }

    public FolderView? Get(string path)
    {
        if (!_byPath.TryGetValue(path, out var node)) return null;
        _order.Remove(node);
        _order.AddLast(node);
        return node.Value;
    }

    public void Set(FolderView view)
    {
        if (_byPath.Remove(view.Path, out var old)) _order.Remove(old);
        _byPath[view.Path] = _order.AddLast(view);
        if (_byPath.Count <= MaxFolders) return;
        _byPath.Remove(_order.First!.Value.Path);
        _order.RemoveFirst();
    }

    public List<FolderView> ToList() => [.. _order];
}
