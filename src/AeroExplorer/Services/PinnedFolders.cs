namespace AeroExplorer.Services;

/// <summary>
/// The folders under Quick access. Until the user changes anything they are Windows' own Desktop,
/// Downloads and so on (wherever those are); after that, the user's list.
/// </summary>
public sealed class PinnedFolders
{
    private readonly Func<IEnumerable<string>> _defaults;
    private List<string>? _custom;

    public PinnedFolders(IEnumerable<string>? saved, Func<IEnumerable<string>> defaults)
    {
        _custom = saved?.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _defaults = defaults;
    }

    /// <summary>What to save: null while the defaults are untouched.</summary>
    public IReadOnlyList<string>? Custom => _custom;

    public IReadOnlyList<string> Paths => _custom ?? _defaults().Where(p => p.Length > 0).Select(Locations.Normalize).ToList();

    public event Action? Changed;

    public bool Contains(string path) => IndexOf(Paths, path) >= 0;

    public void Pin(IEnumerable<string> paths) => Edit(list =>
    {
        foreach (var path in paths)
        {
            if (path != Locations.ThisPc && IndexOf(list, path) < 0) list.Add(Locations.Normalize(path));
        }
    });

    public void Unpin(IEnumerable<string> paths) => Edit(list => list.RemoveAll(p => paths.Any(q => Locations.Same(p, q))));

    public bool CanMove(string path, int step)
    {
        int index = IndexOf(Paths, path);
        return index >= 0 && index + step >= 0 && index + step < Paths.Count;
    }

    public void Move(string path, int step)
    {
        if (!CanMove(path, step)) return;
        Edit(list =>
        {
            int index = IndexOf(list, path);
            (list[index], list[index + step]) = (list[index + step], list[index]);
        });
    }

    private void Edit(Action<List<string>> change)
    {
        var list = Paths.ToList();
        change(list);
        if (list.SequenceEqual(Paths)) return;
        _custom = list;
        Changed?.Invoke();
    }

    private static int IndexOf(IReadOnlyList<string> list, string path)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (Locations.Same(list[i], path)) return i;
        }
        return -1;
    }
}
