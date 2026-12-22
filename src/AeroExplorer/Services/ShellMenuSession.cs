using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Interop;
using static AeroExplorer.Interop.NativeMethods;

namespace AeroExplorer.Services;

/// <summary>One entry of the shell's context menu, read so the app can draw it in its own style.</summary>
public sealed record ShellMenuEntry(
    string Text,
    string Gesture,
    uint Id,
    bool IsSeparator,
    bool IsEnabled,
    bool IsChecked,
    bool IsDefault,
    ImageSource? Icon,
    IntPtr SubMenu,
    int Position)
{
    public bool HasSubMenu => SubMenu != IntPtr.Zero;
}

/// <summary>
/// The Windows context menu (Open with, Send to, 7-Zip, Properties...) kept alive while the app
/// shows its entries as an Aero menu. The menu is never displayed by Windows: its items are read
/// out, and the one picked is run once the Aero menu has closed.
/// </summary>
public sealed class ShellMenuSession : IDisposable
{
    private const int HBMMENU_LAST = 11; // smaller handle values are system-drawn bitmaps, not real ones

    private readonly IntPtr _hwnd;
    private readonly IContextMenu _menu;
    private readonly Action _release;
    private readonly IntPtr _hMenu;
    private readonly string? _directory;
    private readonly Action? _onRename;
    private readonly HashSet<IntPtr> _initialized = [];
    private bool _invoking;
    private bool _disposed;

    private ShellMenuSession(IntPtr hwnd, IContextMenu menu, Action release, IntPtr hMenu, string? directory, Action? onRename)
    {
        _hwnd = hwnd;
        _menu = menu;
        _release = release;
        _hMenu = hMenu;
        _directory = directory;
        _onRename = onRename;
    }

    internal static ShellMenuSession? Create(IntPtr hwnd, IContextMenu menu, Action release, uint flags, string? directory, Action? onRename)
    {
        IntPtr hMenu = CreatePopupMenu();
        try
        {
            menu.QueryContextMenu(hMenu, 0, ShellContextMenuService.FirstCommand, ShellContextMenuService.LastCommand, flags);
            return new ShellMenuSession(hwnd, menu, release, hMenu, directory, onRename);
        }
        catch
        {
            DestroyMenu(hMenu);
            release();
            throw;
        }
    }

    /// <summary>Raised when running a command fails.</summary>
    public event Action<string>? Error;

    public IReadOnlyList<ShellMenuEntry> Items => _disposed ? [] : Read(_hMenu);

    /// <summary>The entries of a submenu. Lazy submenus (Send to, Open with) are filled in first.</summary>
    public IReadOnlyList<ShellMenuEntry> ReadSubMenu(ShellMenuEntry entry)
    {
        if (_disposed || !entry.HasSubMenu) return [];
        if (_initialized.Add(entry.SubMenu)) SendInitMenuPopup(entry.SubMenu, entry.Position);
        return Read(entry.SubMenu);
    }

    /// <summary>Runs an entry's command after the Aero menu has closed, then lets go of the menu.</summary>
    public void InvokeLater(ShellMenuEntry entry, Point screenPoint)
    {
        if (_disposed || entry.HasSubMenu || entry.IsSeparator) return;
        _invoking = true;
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            try
            {
                uint offset = entry.Id - ShellContextMenuService.FirstCommand;
                if (_onRename != null &&
                    string.Equals(ShellContextMenuService.GetVerb(_menu, offset), "rename", StringComparison.OrdinalIgnoreCase))
                {
                    _onRename();
                }
                else
                {
                    ShellContextMenuService.Invoke(_menu, _hwnd, offset, _directory, (int)screenPoint.X, (int)screenPoint.Y);
                }
            }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x800704C7))
            {
                // ERROR_CANCELLED: the person backed out of a dialog the command showed.
            }
            catch (Exception ex)
            {
                Error?.Invoke(ex.Message);
            }
            finally
            {
                Dispose();
            }
        });
    }

    /// <summary>Called when the Aero menu closes: lets go of the menu unless a command is about to run.</summary>
    public void CloseLater() =>
        // Background priority: a click that closed the menu has already asked for its command by then.
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_invoking) Dispose();
        });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DestroyMenu(_hMenu);
        _release();
    }

    private void SendInitMenuPopup(IntPtr subMenu, int position)
    {
        try
        {
            if (_menu is IContextMenu3 menu3)
            {
                IntPtr result = Marshal.AllocHGlobal(IntPtr.Size);
                try
                {
                    menu3.HandleMenuMsg2(WM_INITMENUPOPUP, subMenu, (IntPtr)position, result);
                }
                finally
                {
                    Marshal.FreeHGlobal(result);
                }
            }
            else if (_menu is IContextMenu2 menu2)
            {
                menu2.HandleMenuMsg(WM_INITMENUPOPUP, subMenu, (IntPtr)position);
            }
        }
        catch (COMException)
        {
            // The submenu stays as it is.
        }
    }

    private static List<ShellMenuEntry> Read(IntPtr hMenu)
    {
        var entries = new List<ShellMenuEntry>();
        int count = GetMenuItemCount(hMenu);
        for (int i = 0; i < count; i++)
        {
            var info = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING | MIIM_BITMAP,
            };
            if (!GetMenuItemInfo(hMenu, (uint)i, true, ref info)) continue;

            if ((info.fType & MFT_SEPARATOR) != 0)
            {
                entries.Add(new ShellMenuEntry("", "", 0, true, false, false, false, null, IntPtr.Zero, i));
                continue;
            }

            string text = ReadText(hMenu, i, info.cch);
            if (text.Length == 0) continue; // drawn entirely by its handler: nothing we can show

            string gesture = "";
            int tab = text.IndexOf('\t');
            if (tab >= 0)
            {
                gesture = text[(tab + 1)..];
                text = text[..tab];
            }

            entries.Add(new ShellMenuEntry(
                ToAccessText(text),
                gesture,
                info.wID,
                IsSeparator: false,
                IsEnabled: (info.fState & MFS_DISABLED) == 0,
                IsChecked: (info.fState & MFS_CHECKED) != 0,
                IsDefault: (info.fState & MFS_DEFAULT) != 0,
                ReadIcon(info.hbmpItem),
                info.hSubMenu,
                i));
        }
        return entries;
    }

    private static string ReadText(IntPtr hMenu, int position, uint length)
    {
        if (length == 0) return "";
        IntPtr buffer = Marshal.AllocHGlobal((int)(length + 1) * 2);
        try
        {
            var info = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = MIIM_STRING,
                dwTypeData = buffer,
                cch = length + 1,
            };
            return GetMenuItemInfo(hMenu, (uint)position, true, ref info)
                ? Marshal.PtrToStringUni(buffer) ?? ""
                : "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static ImageSource? ReadIcon(IntPtr hBitmap)
    {
        if ((long)hBitmap is >= -1 and <= HBMMENU_LAST) return null;
        try
        {
            return ShellIconService.BitmapFromHBitmap(hBitmap);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Windows marks access keys with "&amp;"; WPF uses "_".</summary>
    private static string ToAccessText(string text)
    {
        var result = new StringBuilder(text.Length + 4);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '&')
            {
                if (i + 1 < text.Length && text[i + 1] == '&')
                {
                    result.Append('&');
                    i++;
                }
                else
                {
                    result.Append('_');
                }
            }
            else if (c == '_')
            {
                result.Append("__");
            }
            else
            {
                result.Append(c);
            }
        }
        return result.ToString();
    }
}
