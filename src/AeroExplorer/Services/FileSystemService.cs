using System.Globalization;
using System.IO;
using System.Windows.Media;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>One row of a folder listing, built on a background thread.</summary>
public sealed record FileEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long Size,
    DateTime Modified,
    FileAttributes Attributes,
    string TypeName,
    ImageSource? Icon,
    bool IsDrive = false,
    string? SizeDisplay = null);

public static class FileSystemService
{
    /// <summary>Lists a folder (or the drives, for This PC). Throws for missing or inaccessible folders.</summary>
    public static Task<List<FileEntry>> EnumerateAsync(string path, bool showHidden, CancellationToken ct) =>
        Task.Run(() => path == Locations.ThisPc ? EnumerateDrives() : EnumerateFolder(path, showHidden, ct), ct);

    private static List<FileEntry> EnumerateFolder(string path, bool showHidden, CancellationToken ct)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new DirectoryNotFoundException($"Windows can't find '{path}'.");

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            // Not ignoring: an inaccessible root must surface as UnauthorizedAccessException.
            IgnoreInaccessible = false,
            AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };

        var result = new List<FileEntry>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            result.Add(CreateEntry(info));
        }
        return result;
    }

    /// <summary>A listing row for a file or folder (shared by folder listings and search).</summary>
    public static FileEntry CreateEntry(FileSystemInfo info)
    {
        bool isDir = (info.Attributes & FileAttributes.Directory) != 0;
        long size = isDir ? 0 : ((FileInfo)info).Length;
        return new FileEntry(
            info.Name,
            info.FullName,
            isDir,
            size,
            info.LastWriteTime,
            info.Attributes,
            ShellIconService.GetTypeName(info.Name, isDir),
            isDir ? FolderIcons.Get(info.FullName) : ShellIconService.GetGenericIcon(info.Name, isDir));
    }

    private static List<FileEntry> EnumerateDrives()
    {
        var result = new List<FileEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            string root = drive.Name;
            string type = drive.DriveType switch
            {
                DriveType.Fixed => "Local Disk",
                DriveType.Removable => "Removable Disk",
                DriveType.Network => "Network Drive",
                DriveType.CDRom => "CD Drive",
                DriveType.Ram => "RAM Disk",
                _ => "Drive",
            };

            long total = 0;
            string? sizeText = null;
            try
            {
                if (drive.IsReady)
                {
                    total = drive.TotalSize;
                    sizeText = $"{Formatting.HumanSize(drive.AvailableFreeSpace)} free of {Formatting.HumanSize(total)}";
                }
            }
            catch
            {
                // Disconnected network drives and empty card readers throw; list them anyway.
            }

            result.Add(new FileEntry(
                ShellIconService.GetDisplayName(root) ?? root,
                root,
                IsDirectory: true,
                total,
                default,
                FileAttributes.Directory,
                type,
                ShellIconService.GetIconForPath(root),
                IsDrive: true,
                SizeDisplay: sizeText));
        }
        return result;
    }

    /// <summary>Subfolders for the tree and breadcrumb menus, in Explorer's natural order.</summary>
    public static List<string> GetSubfolders(string path, bool showHidden, int limit = int.MaxValue)
    {
        if (path == Locations.ThisPc)
            return DriveInfo.GetDrives().Select(d => d.Name).ToList();

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
        };
        try
        {
            var dirs = Directory.EnumerateDirectories(path, "*", options).Take(limit).ToList();
            dirs.Sort(NaturalComparer.Instance);
            return dirs;
        }
        catch
        {
            return [];
        }
    }
}

/// <summary>Explorer's ordering: "file2" before "file10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    public int Compare(string? x, string? y) => NativeMethods.StrCmpLogicalW(x ?? "", y ?? "");
}

public static class Formatting
{
    /// <summary>Explorer's details-view size: always KB, rounded up.</summary>
    public static string SizeInKb(long bytes) =>
        bytes == 0 ? "0 KB" : Math.Ceiling(bytes / 1024.0).ToString("N0", CultureInfo.CurrentCulture) + " KB";

    public static string HumanSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes:N0} bytes"
            : value.ToString(value >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
