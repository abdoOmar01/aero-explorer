using System.IO;

namespace AeroExplorer.Services;

public enum FileChangeKind
{
    Rename,
    Move,
    Copy,
    New,
    Delete,
    Compress,
    Extract,
}

/// <summary>
/// One thing an operation did: what was at <paramref name="Before"/> is now at <paramref name="After"/>.
/// For copies and new items Before is the source (or empty); for deletes After is in the Recycle Bin.
/// </summary>
public sealed record FileChange(string Before, string After);

/// <param name="Completed">False if the user cancelled any of it.</param>
/// <param name="Changes">What can be undone.</param>
/// <param name="Lasting">How many items can't be put back: they replaced or merged into something, or were deleted for good.</param>
public sealed record FileOperationResult(bool Completed, IReadOnlyList<FileChange> Changes, int Lasting = 0);

/// <summary>Remembers this session's file operations, newest first, and takes them back.</summary>
public sealed class UndoService
{
    private const int MaxSteps = 50;

    private sealed record Step(FileChangeKind Kind, IReadOnlyList<FileChange> Changes);

    private readonly List<Step> _steps = [];

    public bool CanUndo => _steps.Count > 0;

    /// <summary>What Undo would take back, e.g. "Undo Delete".</summary>
    public string Description => CanUndo ? "Undo " + _steps[^1].Kind : "Undo";

    public void Record(FileChangeKind kind, IReadOnlyList<FileChange> changes)
    {
        if (changes.Count == 0) return;
        _steps.Add(new Step(kind, changes));
        if (_steps.Count > MaxSteps) _steps.RemoveAt(0);
    }

    /// <summary>
    /// Takes back the newest operation. Returns the folders it touched. Items that have since gone
    /// or changed place are skipped, and counted in <c>Missing</c>.
    /// </summary>
    public async Task<(IReadOnlyList<string> Folders, IReadOnlyList<string> Restored, int Missing)> UndoAsync(IntPtr owner)
    {
        if (!CanUndo) return ([], [], 0);
        var step = _steps[^1];
        _steps.RemoveAt(_steps.Count - 1);

        var present = await Task.Run(() => step.Changes.Where(c => Exists(c.After)).ToList());
        int missing = step.Changes.Count - present.Count;
        var folders = step.Changes.SelectMany(c => new[] { Path.GetDirectoryName(c.Before), Path.GetDirectoryName(c.After) })
            .OfType<string>().Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (present.Count == 0) return (folders, [], missing);

        bool removes = step.Kind is FileChangeKind.Copy or FileChangeKind.New or FileChangeKind.Compress or FileChangeKind.Extract;
        try
        {
            if (removes)
                await FileOperationService.RecycleForUndoAsync(owner, present.Select(c => c.After).ToList());
            else
                await FileOperationService.PutBackAsync(owner, present);
        }
        finally
        {
            // Whatever wasn't put back (cancelled, or it failed) can be tried again.
            var left = await Task.Run(() => present.Where(c => Exists(c.After) && (removes || !Exists(c.Before))).ToList());
            if (left.Count > 0) _steps.Add(step with { Changes = left });
            if (step.Kind == FileChangeKind.Delete) await Task.Run(() => RemoveRecycleRecords(present));
        }
        return (folders, removes ? [] : present.Select(c => c.Before).ToList(), missing);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// The Recycle Bin keeps a small "$I…" record next to each "$R…" item. Once an item has been
    /// moved back out, its record is of no use to anyone.
    /// </summary>
    private static void RemoveRecycleRecords(IEnumerable<FileChange> changes)
    {
        foreach (var change in changes)
        {
            string name = Path.GetFileName(change.After);
            if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) || Exists(change.After) || !Exists(change.Before)) continue;
            try
            {
                File.Delete(Path.Combine(Path.GetDirectoryName(change.After)!, "$I" + name[2..]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows tidies these up itself.
            }
        }
    }
}
