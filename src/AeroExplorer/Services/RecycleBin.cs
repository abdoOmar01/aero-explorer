using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>The Recycle Bin: shown by Windows Explorer, emptied from here.</summary>
public static class RecycleBin
{
    private const string ParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    public static (string Name, ImageSource? Icon) Describe()
    {
        var icon = ShellIconService.GetVirtualFolderInfo(ParsingName, out string? name);
        return (name ?? "Recycle Bin", icon);
    }

    public static void Open() =>
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose();

    public static bool IsEmpty
    {
        get
        {
            var info = new NativeMethods.SHQUERYRBINFO { cbSize = Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>() };
            return NativeMethods.SHQueryRecycleBin(null, ref info) == 0 && info.i64NumItems == 0;
        }
    }

    /// <summary>Empties it on every drive. Windows asks for confirmation first, and shows the progress.</summary>
    public static void Empty(IntPtr owner)
    {
        var thread = new Thread(() => NativeMethods.SHEmptyRecycleBin(owner, null, 0)) { IsBackground = true, Name = "EmptyRecycleBin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
