using System.IO;
using System.Windows;

namespace AeroExplorer.Services;

/// <summary>What dropping files on a folder should do, following Explorer's rules.</summary>
public static class DropRules
{
    /// <summary>
    /// Ctrl copies, Shift moves; otherwise files move within a drive and copy across drives.
    /// Dropping a folder into itself (or below itself), or files back into their own folder, does nothing.
    /// </summary>
    public static DragDropEffects Decide(IReadOnlyList<string> sources, string? targetFolder,
        DragDropKeyStates keys, DragDropEffects allowed)
    {
        if (sources.Count == 0 || string.IsNullOrEmpty(targetFolder) || targetFolder == Locations.ThisPc)
            return DragDropEffects.None;

        string target = targetFolder.TrimEnd('\\');
        foreach (var source in sources)
        {
            string s = source.TrimEnd('\\');
            if (target.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase))
                return DragDropEffects.None;
        }

        bool ctrl = keys.HasFlag(DragDropKeyStates.ControlKey);
        bool shift = keys.HasFlag(DragDropKeyStates.ShiftKey);

        DragDropEffects wanted;
        if (ctrl && !shift) wanted = DragDropEffects.Copy;
        else if (shift && !ctrl) wanted = DragDropEffects.Move;
        else wanted = SameDrive(sources[0], target) ? DragDropEffects.Move : DragDropEffects.Copy;

        // Moving files into the folder they're already in is a no-op.
        if (wanted == DragDropEffects.Move &&
            sources.All(s => string.Equals(Path.GetDirectoryName(s.TrimEnd('\\'))?.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)))
            return DragDropEffects.None;

        if (allowed.HasFlag(wanted)) return wanted;
        if (allowed.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
        if (allowed.HasFlag(DragDropEffects.Move)) return DragDropEffects.Move;
        return DragDropEffects.None;
    }

    private static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(a)?.TrimEnd('\\'), Path.GetPathRoot(b)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
