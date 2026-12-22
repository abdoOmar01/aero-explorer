using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AeroExplorer.Interop;
using static AeroExplorer.Interop.NativeMethods;

namespace AeroExplorer.Services;

/// <summary>An app-defined entry added above the shell's own menu entries.</summary>
public sealed record CustomMenuItem(string Text, Action? Action, bool Checked = false)
{
    public static readonly CustomMenuItem Separator = new("-", null);
    public bool IsSeparator => Action == null;
}

/// <summary>
/// Shows the real Explorer context menu (Open with, Send to, Properties, 7-Zip...) for files,
/// or for the empty background of a folder. The owner window must forward its messages to
/// <see cref="HandleWindowMessage"/> so owner-drawn submenus work.
/// </summary>
public static class ShellContextMenuService
{
    internal const uint FirstCommand = 1;
    internal const uint LastCommand = 0x7FFF;
    private const uint CustomCommandBase = 0x8000;

    internal const uint CMF_NORMAL = 0x0;
    internal const uint CMF_EXPLORE = 0x4;
    internal const uint CMF_CANRENAME = 0x10;
    internal const uint CMF_EXTENDEDVERBS = 0x100;

    private const uint GCS_VERBW = 0x4;
    private const uint CMIC_MASK_UNICODE = 0x4000;
    private const uint CMIC_MASK_SHIFT_DOWN = 0x10000000;
    private const uint CMIC_MASK_PTINVOKE = 0x20000000;
    private const uint CMIC_MASK_CONTROL_DOWN = 0x40000000;
    private const int SW_SHOWNORMAL = 1;

    private static IContextMenu2? _activeMenu2;
    private static IContextMenu3? _activeMenu3;

    /// <summary>Lets the open shell menu draw its submenus. Returns true when the message was handled.</summary>
    public static bool HandleWindowMessage(int msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (msg != WM_INITMENUPOPUP && msg != WM_DRAWITEM && msg != WM_MEASUREITEM && msg != WM_MENUCHAR)
            return false;

        if (_activeMenu3 != null)
        {
            IntPtr resultPtr = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(resultPtr, IntPtr.Zero);
                if (_activeMenu3.HandleMenuMsg2((uint)msg, wParam, lParam, resultPtr) == 0)
                {
                    result = Marshal.ReadIntPtr(resultPtr);
                    return true;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(resultPtr);
            }
        }
        else if (_activeMenu2 != null && msg != WM_MENUCHAR)
        {
            if (_activeMenu2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
            {
                result = msg == WM_INITMENUPOPUP ? IntPtr.Zero : new IntPtr(1);
                return true;
            }
        }
        return false;
    }

    /// <summary>Context menu for files or folders that all live in the same folder.</summary>
    public static void ShowForItems(IntPtr hwnd, IReadOnlyList<string> paths, int x, int y, Action? onRename)
    {
        WithItemsMenu(hwnd, paths, menu =>
        {
            uint flags = CMF_NORMAL | CMF_EXPLORE | (onRename != null ? CMF_CANRENAME : 0);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) flags |= CMF_EXTENDEDVERBS;
            RunMenu(hwnd, menu, x, y, flags, Path.GetDirectoryName(paths[0]), onRename, null);
        });
    }

    /// <summary>Runs a verb such as "properties" on items without showing a menu.</summary>
    public static void InvokeVerb(IntPtr hwnd, IReadOnlyList<string> paths, string verb)
    {
        WithItemsMenu(hwnd, paths, menu =>
        {
            IntPtr hMenu = CreatePopupMenu();
            IntPtr ansiVerb = Marshal.StringToHGlobalAnsi(verb);
            IntPtr unicodeVerb = Marshal.StringToHGlobalUni(verb);
            try
            {
                // Some handlers only resolve verbs after the menu was built once.
                menu.QueryContextMenu(hMenu, 0, FirstCommand, LastCommand, CMF_NORMAL);
                var info = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    fMask = CMIC_MASK_UNICODE,
                    hwnd = hwnd,
                    lpVerb = ansiVerb,
                    lpVerbW = unicodeVerb,
                    lpDirectory = Path.GetDirectoryName(paths[0]),
                    lpDirectoryW = Path.GetDirectoryName(paths[0]),
                    nShow = SW_SHOWNORMAL,
                };
                menu.InvokeCommand(ref info);
            }
            finally
            {
                Marshal.FreeHGlobal(ansiVerb);
                Marshal.FreeHGlobal(unicodeVerb);
                DestroyMenu(hMenu);
            }
        });
    }

    /// <summary>Builds the shell's IContextMenu for items of one folder and hands it to <paramref name="use"/>.</summary>
    private static void WithItemsMenu(IntPtr hwnd, IReadOnlyList<string> paths, Action<IContextMenu> use)
    {
        var created = CreateItemsMenu(hwnd, paths);
        if (created == null) return;
        try
        {
            use(created.Value.Menu);
        }
        finally
        {
            created.Value.Release();
        }
    }

    /// <summary>
    /// The shell's IContextMenu for items of one folder, and how to let go of it afterwards
    /// (null if the items can't be found).
    /// </summary>
    private static (IContextMenu Menu, Action Release)? CreateItemsMenu(IntPtr hwnd, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;

        var absolutePidls = new List<IntPtr>();
        object? parentFolder = null;
        object? menu = null;
        void Release()
        {
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (parentFolder != null) Marshal.ReleaseComObject(parentFolder);
            foreach (var pidl in absolutePidls) ILFree(pidl);
        }

        try
        {
            var childPidls = new IntPtr[paths.Count];
            Guid shellFolderId = typeof(IShellFolder).GUID;
            for (int i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out IntPtr pidl, 0, out _) != 0) { Release(); return null; }
                absolutePidls.Add(pidl);
                if (SHBindToParent(pidl, ref shellFolderId, out IntPtr parentPtr, out IntPtr childPidl) != 0) { Release(); return null; }
                if (i == 0) parentFolder = Marshal.GetObjectForIUnknown(parentPtr);
                Marshal.Release(parentPtr);
                childPidls[i] = childPidl; // points inside the absolute pidl, which we keep alive
            }

            Guid contextMenuId = typeof(IContextMenu).GUID;
            ((IShellFolder)parentFolder!).GetUIObjectOf(hwnd, (uint)childPidls.Length, childPidls, ref contextMenuId, IntPtr.Zero, out IntPtr menuPtr);
            menu = Marshal.GetObjectForIUnknown(menuPtr);
            Marshal.Release(menuPtr);
            return ((IContextMenu)menu, Release);
        }
        catch
        {
            Release();
            throw;
        }
    }

    /// <summary>The shell's menu for items, kept open so it can be shown as an Aero menu.</summary>
    public static ShellMenuSession? OpenForItems(IntPtr hwnd, IReadOnlyList<string> paths, bool extendedVerbs, Action? onRename)
    {
        var created = CreateItemsMenu(hwnd, paths);
        if (created == null) return null;
        uint flags = CMF_NORMAL | CMF_EXPLORE | (onRename != null ? CMF_CANRENAME : 0) | (extendedVerbs ? CMF_EXTENDEDVERBS : 0);
        return ShellMenuSession.Create(hwnd, created.Value.Menu, created.Value.Release, flags, Path.GetDirectoryName(paths[0]), onRename);
    }

    /// <summary>The shell's menu for the empty area of a folder (New, Paste, Properties...).</summary>
    public static ShellMenuSession? OpenForBackground(IntPtr hwnd, string folder, bool extendedVerbs)
    {
        var created = CreateBackgroundMenu(hwnd, folder);
        if (created == null) return null;
        return ShellMenuSession.Create(hwnd, created.Value.Menu, created.Value.Release,
            CMF_NORMAL | (extendedVerbs ? CMF_EXTENDEDVERBS : 0), folder, null);
    }

    private static (IContextMenu Menu, Action Release)? CreateBackgroundMenu(IntPtr hwnd, string folder)
    {
        object? desktop = null;
        object? shellFolder = null;
        object? menu = null;
        IntPtr pidl = IntPtr.Zero;
        void Release()
        {
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (shellFolder != null) Marshal.ReleaseComObject(shellFolder);
            if (desktop != null) Marshal.ReleaseComObject(desktop);
            if (pidl != IntPtr.Zero) ILFree(pidl);
        }

        try
        {
            if (SHParseDisplayName(folder, IntPtr.Zero, out pidl, 0, out _) != 0 ||
                SHGetDesktopFolder(out IntPtr desktopPtr) != 0)
            {
                Release();
                return null;
            }
            desktop = Marshal.GetObjectForIUnknown(desktopPtr);
            Marshal.Release(desktopPtr);

            Guid shellFolderId = typeof(IShellFolder).GUID;
            ((IShellFolder)desktop).BindToObject(pidl, IntPtr.Zero, ref shellFolderId, out IntPtr folderPtr);
            shellFolder = Marshal.GetObjectForIUnknown(folderPtr);
            Marshal.Release(folderPtr);

            Guid contextMenuId = typeof(IContextMenu).GUID;
            ((IShellFolder)shellFolder).CreateViewObject(hwnd, ref contextMenuId, out IntPtr menuPtr);
            menu = Marshal.GetObjectForIUnknown(menuPtr);
            Marshal.Release(menuPtr);
            return ((IContextMenu)menu, Release);
        }
        catch (COMException)
        {
            Release();
            return null;
        }
    }

    /// <summary>Menu for the empty area of a folder: our own entries, then the shell's (New, Paste, Properties...).</summary>
    public static void ShowForBackground(IntPtr hwnd, string? folder, int x, int y, IReadOnlyList<CustomMenuItem> customItems)
    {
        // Without a folder (or if Windows can't make its menu) only our own entries are shown.
        var created = folder != null ? CreateBackgroundMenu(hwnd, folder) : null;
        try
        {
            RunMenu(hwnd, created?.Menu, x, y, CMF_NORMAL, folder, null, customItems);
        }
        finally
        {
            created?.Release();
        }
    }

    private static void RunMenu(IntPtr hwnd, IContextMenu? menu, int x, int y, uint flags, string? directory,
        Action? onRename, IReadOnlyList<CustomMenuItem>? customItems)
    {
        IntPtr hMenu = CreatePopupMenu();
        try
        {
            if (customItems != null)
            {
                for (int i = 0; i < customItems.Count; i++)
                {
                    var item = customItems[i];
                    if (item.IsSeparator)
                        AppendMenu(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
                    else
                        AppendMenu(hMenu, MF_STRING | (item.Checked ? MF_CHECKED : 0), (UIntPtr)(CustomCommandBase + (uint)i), item.Text);
                }
                if (menu != null && customItems.Count > 0) AppendMenu(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
            }

            if (menu != null)
            {
                menu.QueryContextMenu(hMenu, (uint)GetMenuItemCount(hMenu), FirstCommand, LastCommand, flags);
                _activeMenu2 = menu as IContextMenu2;
                _activeMenu3 = menu as IContextMenu3;
            }

            uint command;
            try
            {
                command = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, hwnd, IntPtr.Zero);
            }
            finally
            {
                _activeMenu2 = null;
                _activeMenu3 = null;
            }

            if (command == 0) return;

            if (command >= CustomCommandBase)
            {
                int index = (int)(command - CustomCommandBase);
                if (customItems != null && index < customItems.Count) customItems[index].Action?.Invoke();
                return;
            }

            if (menu == null) return;
            uint offset = command - FirstCommand;
            if (onRename != null && string.Equals(GetVerb(menu, offset), "rename", StringComparison.OrdinalIgnoreCase))
            {
                onRename();
                return;
            }
            Invoke(menu, hwnd, offset, directory, x, y);
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    internal static string? GetVerb(IContextMenu menu, uint offset)
    {
        IntPtr buffer = Marshal.AllocHGlobal(1024);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            return menu.GetCommandString((UIntPtr)offset, GCS_VERBW, IntPtr.Zero, buffer, 512) == 0
                ? Marshal.PtrToStringUni(buffer)
                : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static void Invoke(IContextMenu menu, IntPtr hwnd, uint offset, string? directory, int x, int y)
    {
        uint mask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mask |= CMIC_MASK_CONTROL_DOWN;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mask |= CMIC_MASK_SHIFT_DOWN;

        var info = new CMINVOKECOMMANDINFOEX
        {
            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = mask,
            hwnd = hwnd,
            lpVerb = (IntPtr)offset,
            lpVerbW = (IntPtr)offset,
            lpDirectory = directory,
            lpDirectoryW = directory,
            nShow = SW_SHOWNORMAL,
            ptInvoke = new POINT(x, y),
        };
        menu.InvokeCommand(ref info);
    }
}
