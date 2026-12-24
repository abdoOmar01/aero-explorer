using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace AeroExplorer.Services;

/// <summary>
/// Searches the subfolders of a folder by name, streaming matches back in batches.
/// The folder's own items aren't included: the search box already filters those.
/// </summary>
public static class FileSearchService
{
    public const int MaxResults = 5000;
    private static readonly TimeSpan BatchInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Calls <paramref name="onBatch"/> (on a background thread) with groups of matches.
    /// Returns true if the search stopped early because it reached <see cref="MaxResults"/>.
    /// </summary>
    public static Task<bool> SearchAsync(string root, string query, bool showHidden,
        Action<List<FileEntry>> onBatch, CancellationToken ct) =>
        Task.Run(() => Search(root, query, showHidden, onBatch, ct), ct);

    private static bool Search(string root, string query, bool showHidden, Action<List<FileEntry>> onBatch, CancellationToken ct)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var skip = showHidden ? (FileAttributes)0 : FileAttributes.Hidden | FileAttributes.System;

        var matcher = new NameMatcher(query);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = skip,
            ReturnSpecialDirectories = false,
        };

        var matches = new FileSystemEnumerable<FileSystemInfo>(rootFull,
            (ref FileSystemEntry entry) => entry.ToFileSystemInfo(), options)
        {
            // Matching on the raw entry avoids allocating anything for the many non-matches.
            // Checking for cancellation here too, so a search with few matches still stops promptly.
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                ct.ThrowIfCancellationRequested();
                return !FileSystemService.IsProtected(entry.Attributes) && matcher.IsMatch(entry.FileName) &&
                       !IsRoot(entry.Directory, rootFull);
            },
            // Junctions and symbolic links can loop back on themselves; don't follow them.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0 && !FileSystemService.IsProtected(entry.Attributes),
        };

        var batch = new List<FileEntry>();
        var clock = Stopwatch.StartNew();
        int count = 0;
        foreach (var info in matches)
        {
            ct.ThrowIfCancellationRequested();
            FileEntry row;
            try
            {
                row = FileSystemService.CreateEntry(info);
            }
            catch (IOException)
            {
                continue; // deleted while we looked
            }
            batch.Add(row);
            if (++count >= MaxResults)
            {
                onBatch(batch);
                return true;
            }
            if (clock.Elapsed >= BatchInterval)
            {
                onBatch(batch);
                batch = [];
                clock.Restart();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (batch.Count > 0) onBatch(batch);
        return false;
    }

    private static bool IsRoot(ReadOnlySpan<char> directory, string rootFull) =>
        Path.TrimEndingDirectorySeparator(directory).Equals(rootFull, StringComparison.OrdinalIgnoreCase);
}
