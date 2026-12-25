using System.Globalization;
using System.IO;
using System.Windows.Media;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>What sorting needs to know about a file, folder or drive.</summary>
public interface IFileRow
{
    string Name { get; }
    string FullPath { get; }
    string TypeName { get; }
    bool IsDirectory { get; }
    bool IsDrive { get; }
    long Size { get; }
    DateTime Modified { get; }
}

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
    string? SizeDisplay = null,
    double? UsedFraction = null) : IFileRow;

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
            if (IsProtected(info.Attributes)) continue;
            result.Add(CreateEntry(info));
        }
        return result;
    }

    /// <summary>
    /// Windows' own files, like desktop.ini and System Volume Information (both hidden and system).
    /// Like Explorer, "Hidden items" doesn't show these.
    /// </summary>
    public static bool IsProtected(FileAttributes attributes) =>
        (attributes & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System);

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

    // A disconnected network drive can take half a minute to give up; the others shouldn't wait for it.
    private static readonly TimeSpan DriveTimeout = TimeSpan.FromSeconds(2);

    /// <summary>The drives, each looked at on its own thread. Ones that don't answer in time are still listed.</summary>
    public static List<FileEntry> EnumerateDrives()
    {
        var drives = DriveInfo.GetDrives();
        var details = drives.Select(d => Task.Run(() => ReadDrive(d))).ToArray();
        try
        {
            Task.WaitAll(details, DriveTimeout);
        }
        catch (AggregateException)
        {
            // Handled per drive below.
        }
        return drives.Select((drive, i) => details[i].IsCompletedSuccessfully
            ? details[i].Result
            : DriveEntry(drive, drive.Name.TrimEnd('\\'), 0, "Not responding", null)).ToList();
    }

    private static FileEntry ReadDrive(DriveInfo drive)
    {
        long total = 0;
        string? sizeText = null;
        double? used = null;
        try
        {
            if (drive.IsReady)
            {
                total = drive.TotalSize;
                long free = drive.AvailableFreeSpace;
                used = UsedFraction(total, free);
                sizeText = $"{Formatting.HumanSize(free)} free of {Formatting.HumanSize(total)}";
            }
        }
        catch
        {
            // Disconnected network drives and empty card readers throw; list them anyway.
        }
        return DriveEntry(drive, ShellIconService.RefreshDisplayName(drive.Name) ?? drive.Name, total, sizeText,
            ShellIconService.GetIconForPath(drive.Name), used);
    }

    /// <summary>How full a drive has to be to show in red.</summary>
    public const double NearlyFull = 0.9;

    /// <summary>The part of a drive that's in use, 0 to 1 (null if it has no size, like an empty card reader).</summary>
    public static double? UsedFraction(long total, long free) => total > 0 ? Math.Clamp((double)(total - free) / total, 0, 1) : null;

    private static FileEntry DriveEntry(DriveInfo drive, string name, long total, string? sizeText, ImageSource? icon,
        double? used = null)
    {
        string type = drive.DriveType switch
        {
            DriveType.Fixed => "Local Disk",
            DriveType.Removable => "Removable Disk",
            DriveType.Network => "Network Drive",
            DriveType.CDRom => "CD Drive",
            DriveType.Ram => "RAM Disk",
            _ => "Drive",
        };
        return new FileEntry(name, drive.Name, IsDirectory: true, total, default, FileAttributes.Directory, type,
            icon ?? Locations.ThisPcIcon, IsDrive: true, SizeDisplay: sizeText, UsedFraction: used);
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
            var dirs = new DirectoryInfo(path).EnumerateDirectories("*", options)
                .Where(d => !IsProtected(d.Attributes)).Take(limit).Select(d => d.FullName).ToList();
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
