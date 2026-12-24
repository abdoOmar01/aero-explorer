using System.Collections.Specialized;
using System.IO;
using System.Windows;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>File clipboard in Explorer's format, so copy/cut/paste works with Explorer too.</summary>
public static class ClipboardService
{
    private const string DropEffectFormat = "Preferred DropEffect";
    private const int DropEffectCopy = 1;
    private const int DropEffectMove = 2;
    private const int DropEffectLink = 4;

    public static void SetFiles(IEnumerable<string> paths, bool cut)
    {
        var files = new StringCollection();
        files.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);
        int effect = cut ? DropEffectMove : DropEffectCopy | DropEffectLink;
        data.SetData(DropEffectFormat, new MemoryStream(BitConverter.GetBytes(effect)));
        // Another app may hold the clipboard open for a moment; retry briefly before giving up.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 5)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Files on the clipboard and whether they were cut, or null when there are none.</summary>
    public static (string[] Files, bool Cut)? GetFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return null;
            var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
            if (files.Length == 0) return null;

            bool cut = false;
            if (Clipboard.GetData(DropEffectFormat) is MemoryStream stream)
            {
                var bytes = new byte[4];
                if (stream.Read(bytes, 0, 4) == 4)
                {
                    int effect = BitConverter.ToInt32(bytes, 0);
                    cut = (effect & DropEffectMove) != 0 && (effect & DropEffectCopy) == 0;
                }
            }
            return (files, cut);
        }
        catch
        {
            return null; // Clipboard busy or holding data we can't read.
        }
    }

    /// <summary>Identifies what's on the clipboard now, for <see cref="ClearIfUnchanged"/>.</summary>
    public static uint Version => NativeMethods.GetClipboardSequenceNumber();

    /// <summary>Clears the clipboard, unless something else was copied since <paramref name="version"/>.</summary>
    public static void ClearIfUnchanged(uint version)
    {
        if (Version != version) return;
        try { Clipboard.Clear(); } catch { /* clipboard busy */ }
    }
}
