using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>Reads shortcut (.lnk) files, so a shortcut to a folder can open inside the app.</summary>
public static class ShortcutService
{
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    public static bool IsShortcut(string path) =>
        Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder a shortcut points at, or null if it points at anything else (or nowhere).</summary>
    public static async Task<string?> GetTargetFolderAsync(string shortcut)
    {
        if (!IsShortcut(shortcut)) return null;
        string? target = ReadTarget(shortcut);
        if (string.IsNullOrEmpty(target)) return null;
        // The target may be on a slow or missing network drive.
        return await Task.Run(() => Directory.Exists(target)) ? target : null;
    }

    private static string? ReadTarget(string shortcut)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid, throwOnError: true)!);
            ((IPersistFile)link!).Load(shortcut, 0);
            var target = new StringBuilder(1024);
            return ((IShellLinkW)link).GetPath(target, target.Capacity, IntPtr.Zero, 0) == 0 ? target.ToString() : null;
        }
        catch
        {
            return null; // Damaged or unreadable: Windows gets to explain when it's opened.
        }
        finally
        {
            if (link != null) Marshal.ReleaseComObject(link);
        }
    }
}
