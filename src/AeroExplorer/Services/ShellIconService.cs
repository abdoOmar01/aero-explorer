using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AeroExplorer.Interop;
using static AeroExplorer.Interop.NativeMethods;

namespace AeroExplorer.Services;

/// <summary>
/// Icons, type names and thumbnails from the Windows shell. Generic icons are cached by extension;
/// every returned image is frozen so it can cross threads.
/// </summary>
public static class ShellIconService
{
    private const string FolderKey = "<folder>";
    private const string NoExtensionKey = "<none>";

    private static readonly ConcurrentDictionary<string, ImageSource?> GenericIcons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> DisplayNames = new(StringComparer.OrdinalIgnoreCase);

    // Files whose icon depends on the file itself, not just the extension.
    private static readonly HashSet<string> UniqueIconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".scr", ".msc", ".cpl", ".appref-ms",
    };

    public static bool HasUniqueIcon(string path, bool isDirectory) =>
        !isDirectory && UniqueIconExtensions.Contains(Path.GetExtension(path));

    private static string KeyFor(string name, bool isDirectory)
    {
        if (isDirectory) return FolderKey;
        string ext = Path.GetExtension(name);
        return ext.Length > 0 ? ext : NoExtensionKey;
    }

    /// <summary>Small icon shared by every item of this kind (folder, or file with this extension). Fast and cached.</summary>
    public static ImageSource? GetGenericIcon(string name, bool isDirectory) =>
        GenericIcons.GetOrAdd(KeyFor(name, isDirectory), key =>
        {
            string probe = key switch
            {
                FolderKey => "folder",
                NoExtensionKey => "file",
                _ => "file" + key,
            };
            uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            return LoadIcon(probe, attrs, SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
        });

    public static string GetTypeName(string name, bool isDirectory) =>
        TypeNames.GetOrAdd(KeyFor(name, isDirectory), key =>
        {
            if (key == NoExtensionKey) return "File";
            string probe = key == FolderKey ? "folder" : "file" + key;
            uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            var info = new SHFILEINFO();
            SHGetFileInfo(probe, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES);
            if (!string.IsNullOrEmpty(info.szTypeName)) return info.szTypeName;
            return key == FolderKey ? "File folder" : key.TrimStart('.').ToUpperInvariant() + " File";
        });

    /// <summary>The real icon of a specific file, folder or drive (reads the item, so it can be slow).</summary>
    public static ImageSource? GetIconForPath(string path, bool small = true) =>
        LoadIcon(path, 0, small ? SHGFI_SMALLICON : SHGFI_LARGEICON);

    /// <summary>Localized display name, e.g. "Local Disk (C:)" for C:\ or "Downloads".</summary>
    public static string? GetDisplayName(string path)
    {
        return DisplayNames.TryGetValue(path, out var cached) ? cached : RefreshDisplayName(path);
    }

    /// <summary>
    /// Asks Windows for the name again (a drive can be renamed, or its letter reused by another one).
    /// Can be slow for drives; <see cref="GetDisplayName"/> then returns the new name at once.
    /// </summary>
    public static string? RefreshDisplayName(string path)
    {
        var info = new SHFILEINFO();
        IntPtr ok = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_DISPLAYNAME);
        if (ok == IntPtr.Zero || string.IsNullOrEmpty(info.szDisplayName)) return null;
        DisplayNames[path] = info.szDisplayName;
        return info.szDisplayName;
    }

    /// <summary>Icon and name of a virtual shell location such as "::{20D04FE0-...}" (This PC).</summary>
    public static ImageSource? GetVirtualFolderInfo(string parsingName, out string? displayName)
    {
        displayName = null;
        if (SHParseDisplayName(parsingName, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
            return null;
        try
        {
            var info = new SHFILEINFO();
            SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_PIDL | SHGFI_DISPLAYNAME | SHGFI_ICON | SHGFI_SMALLICON);
            displayName = string.IsNullOrEmpty(info.szDisplayName) ? null : info.szDisplayName;
            return IconToImage(info.hIcon);
        }
        finally
        {
            ILFree(pidl);
        }
    }

    private static ImageSource? LoadIcon(string path, uint attrs, uint flags)
    {
        var info = new SHFILEINFO();
        IntPtr ok = SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags | SHGFI_ICON);
        if (ok == IntPtr.Zero) return null;
        return IconToImage(info.hIcon);
    }

    private static ImageSource? IconToImage(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    /// <summary>
    /// Thumbnail (pictures, videos, documents) or large icon for anything else.
    /// Call it from an STA background thread.
    /// </summary>
    public static BitmapSource? GetThumbnail(string path, int pixelSize)
    {
        object? comObject = null;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out comObject);
            var factory = (IShellItemImageFactory)comObject;
            int hr = factory.GetImage(new NativeSize(pixelSize, pixelSize), SIIGBF.ResizeToFit, out IntPtr hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;
            try
            {
                return BitmapFromHBitmap(hBitmap);
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (comObject != null) Marshal.ReleaseComObject(comObject);
        }
    }

    /// <summary>
    /// Converts a 32-bit bitmap while keeping its alpha channel (CreateBitmapSourceFromHBitmap drops it).
    /// The pixels are fetched with GetDIBits as top-down rows: the shell hands back bitmaps whose raw
    /// memory is sometimes top-down and sometimes bottom-up (e.g. empty vs. non-empty folders) while the
    /// header claims bottom-up for both, so reading the raw bits directly flips some of them.
    /// </summary>
    public static BitmapSource? BitmapFromHBitmap(IntPtr hBitmap)
    {
        int size = Marshal.SizeOf<DIBSECTION>();
        if (GetObject(hBitmap, size, out DIBSECTION dib) == size && dib.dsBm.bmBitsPixel == 32)
        {
            int width = dib.dsBm.bmWidth;
            int height = Math.Abs(dib.dsBm.bmHeight);
            int stride = width * 4;
            var pixels = new byte[stride * height];

            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // negative = top-down rows
                biPlanes = 1,
                biBitCount = 32,
            };
            IntPtr screenDc = GetDC(IntPtr.Zero);
            int lines;
            try
            {
                lines = GetDIBits(screenDc, hBitmap, 0, (uint)height, pixels, ref header, DIB_RGB_COLORS);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
            if (lines != height) return null;

            bool hasAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0) { hasAlpha = true; break; }
            }

            var format = hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32;
            var bitmap = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }

        var fallback = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        fallback.Freeze();
        return fallback;
    }
}
