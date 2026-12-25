using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>Path helpers and well-known places (This PC, Quick access folders).</summary>
public static class Locations
{
    /// <summary>Sentinel path for the virtual "This PC" view listing the drives.</summary>
    public const string ThisPc = "::ThisPC";

    private const string ThisPcParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    private static string? _thisPcName;
    private static ImageSource? _thisPcIcon;
    private static bool _thisPcLoaded;

    public static string ThisPcName
    {
        get { EnsureThisPc(); return _thisPcName ?? "This PC"; }
    }

    public static ImageSource? ThisPcIcon
    {
        get { EnsureThisPc(); return _thisPcIcon; }
    }

    private static void EnsureThisPc()
    {
        if (_thisPcLoaded) return;
        _thisPcLoaded = true;
        _thisPcIcon = ShellIconService.GetVirtualFolderInfo(ThisPcParsingName, out _thisPcName);
    }

    public static string DownloadsPath
    {
        get
        {
            if (NativeMethods.SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out IntPtr ptr) == 0)
            {
                try
                {
                    string? path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrEmpty(path)) return path;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    public static IReadOnlyList<(string Name, string Path)> QuickAccessFolders() =>
    [
        ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
        ("Downloads", DownloadsPath),
        ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
        ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
        ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
    ];

    /// <summary>Turns typed input ("downloads", "%TEMP%", "C:", "This PC") into a normalized path, or null.</summary>
    public static string? Resolve(string? input)
    {
        if (input == null) return null;
        input = input.Trim().Trim('"');
        if (input.Length == 0) return null;

        if (input == ThisPc ||
            input.Equals("This PC", StringComparison.OrdinalIgnoreCase) ||
            input.Equals("Computer", StringComparison.OrdinalIgnoreCase) ||
            input.Equals(ThisPcName, StringComparison.OrdinalIgnoreCase))
        {
            return ThisPc;
        }

        foreach (var (name, path) in QuickAccessFolders())
        {
            if (input.Equals(name, StringComparison.OrdinalIgnoreCase)) return Normalize(path);
        }

        // A folder can really be called "%NAME%"; only expand it when it isn't one.
        if (input.Contains('%') && !(Path.IsPathFullyQualified(input) && Directory.Exists(input)))
            input = Environment.ExpandEnvironmentVariables(input);
        if (input == "~" || input.StartsWith("~\\") || input.StartsWith("~/"))
        {
            input = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + input[1..];
        }

        // "C:" alone would mean "current directory on C:", Explorer treats it as the drive root.
        if (input.Length == 2 && input[1] == ':' && char.IsLetter(input[0])) input += "\\";

        try
        {
            if (!Path.IsPathRooted(input)) return null;
            return Normalize(Path.GetFullPath(input));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A folder or file named on the command line: relative to <paramref name="workingFolder"/> if it
    /// exists there, otherwise anything the address bar would understand.
    /// </summary>
    public static string ResolveArgument(string argument, string workingFolder)
    {
        argument = argument.Trim().Trim('"');
        try
        {
            string full = Path.GetFullPath(argument, workingFolder);
            if (argument.Length > 0 && !(argument.Length == 2 && argument[1] == ':') && (Directory.Exists(full) || File.Exists(full)))
                return Normalize(full);
        }
        catch (ArgumentException)
        {
            // Not a path; it may still be a name like "This PC".
        }
        return Resolve(argument) ?? argument;
    }

    /// <summary>A real path (not something typed) in normalized form, or null if it isn't one.</summary>
    public static string? FromPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (path == ThisPc) return ThisPc;
        try
        {
            return Path.IsPathFullyQualified(path) ? Normalize(Path.GetFullPath(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    public static string Normalize(string fullPath)
    {
        if (fullPath == ThisPc) return fullPath;
        string? root = Path.GetPathRoot(fullPath);
        if (root != null && string.Equals(fullPath.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            // Drive roots keep their backslash ("C:\"), UNC share roots don't need one.
            return root.Length == 2 && root[1] == ':' ? root + "\\" : root;
        }
        return fullPath.TrimEnd('\\', '/');
    }

    /// <summary>Parent folder; a drive's parent is This PC, and This PC has none.</summary>
    public static string? GetParent(string path)
    {
        if (path == ThisPc) return null;
        try
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || Same(root, path)) return ThisPc;
            string? parent = Path.GetDirectoryName(path.TrimEnd('\\'));
            return string.IsNullOrEmpty(parent) ? ThisPc : Normalize(parent);
        }
        catch
        {
            return ThisPc;
        }
    }

    public static bool Same(string? a, string? b) =>
        string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Last segment of a path for display: folder name, drive display name, or This PC.</summary>
    public static string DisplayNameOf(string path)
    {
        if (path == ThisPc) return ThisPcName;
        string? root = Path.GetPathRoot(path);
        if (root != null && Same(root, path)) return ShellIconService.GetDisplayName(root) ?? root;
        return Path.GetFileName(path.TrimEnd('\\'));
    }
}
