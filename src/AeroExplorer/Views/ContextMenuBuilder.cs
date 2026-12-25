using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>
/// The app's own Aero context menus. Each ends with "More options", which opens the full
/// Windows menu (shell extensions like 7-Zip, Send to, Share...) at the same spot.
/// </summary>
public static class ContextMenuBuilder
{
    /// <summary>Menu for the selected files, folders or drives.</summary>
    public static ContextMenu ForSelection(TabViewModel tab, IReadOnlyList<FileItemViewModel> items, Point nativeScreenPoint)
    {
        var menu = new ContextMenu();
        var paths = items.Select(i => i.FullPath).ToList();
        bool allDrives = items.All(i => i.IsDrive);
        var folders = items.Where(i => i.IsDirectory).ToList();
        var single = items.Count == 1 ? items[0] : null;

        var open = Item("_Open", single?.Icon, () => tab.OpenSelected());
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        if (folders.Count > 0)
        {
            menu.Items.Add(Item(folders.Count == 1 ? "Open in new _tab" : "Open in new _tabs", "IconNewTab", tab.OpenSelectedFoldersInNewTabs));
            if (folders.Count == items.Count) menu.Items.Add(PinItem(tab.Main, paths));
        }
        if (single is { IsDirectory: false })
            menu.Items.Add(Item("Open _with…", "IconOpenWith", () => tab.LaunchFile(single.FullPath, "openas")));
        if (single is { FolderText.Length: > 0 })
            menu.Items.Add(Item("Open file _location", FolderIcons.Plain(false), () => _ = tab.OpenItemLocationAsync(single)));

        if (!allDrives)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Cu_t", "IconCut", command: tab.CutCommand, gesture: "Ctrl+X"));
            menu.Items.Add(Item("_Copy", "IconCopy", command: tab.CopyCommand, gesture: "Ctrl+C"));
            if (single is { IsDirectory: true })
            {
                var paste = Item("_Paste into folder", "IconPaste", () => _ = tab.PasteIntoAsync(single.FullPath));
                paste.IsEnabled = ClipboardHasFiles();
                menu.Items.Add(paste);
            }
            menu.Items.Add(new Separator());
            if (items.All(i => !i.IsDirectory && i.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            {
                var extract = Item("E_xtract here", "IconZip", () => _ = tab.Main.ExtractAsync(tab, paths));
                extract.IsEnabled = !tab.Main.IsZipping;
                menu.Items.Add(extract);
            }
            if (tab.CanCreateHere())
            {
                var compress = Item("Compress to _ZIP", "IconZip", () => _ = tab.Main.CompressAsync(tab, paths, tab.CurrentPath));
                compress.IsEnabled = !tab.Main.IsZipping;
                menu.Items.Add(compress);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rena_me", "IconRename", command: tab.RenameCommand, gesture: "F2"));
            menu.Items.Add(Item("_Delete", "IconDelete", command: tab.DeleteCommand, gesture: "Del"));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy as p_ath", "IconCopyPath", tab.CopySelectionAsPath));
        menu.Items.Add(Item("P_roperties", "IconProperties", () => tab.ShowProperties(paths), gesture: "Alt+Enter"));
        menu.Items.Add(new Separator());
        menu.Items.Add(MoreOptions(menu, nativeScreenPoint, extended => tab.OpenShellMenu(forSelection: true, extended),
            () => tab.ShowShellMenu(forSelection: true, (int)nativeScreenPoint.X, (int)nativeScreenPoint.Y), tab.ShowError));
        return menu;
    }

    /// <summary>Menu for the empty space of the folder.</summary>
    public static ContextMenu ForBackground(TabViewModel tab, Point nativeScreenPoint)
    {
        var menu = new ContextMenu();

        var view = Item("_View", ViewModes.Info(tab.ViewMode).IconKey);
        AddViewItems(view.Items, tab);
        menu.Items.Add(view);

        var sort = Item("_Sort by", "IconSort");
        foreach (var (column, label) in new[]
                 {
                     (SortColumn.Name, "_Name"), (SortColumn.Modified, "Date _modified"),
                     (SortColumn.Type, "_Type"), (SortColumn.Size, "_Size"),
                 })
        {
            sort.Items.Add(Choice(label, null, tab.SortColumn == column, () => tab.SetSort(column, tab.SortAscending)));
        }
        sort.Items.Add(new Separator());
        sort.Items.Add(Choice("_Ascending", null, tab.SortAscending, () => tab.SetSort(tab.SortColumn, true)));
        sort.Items.Add(Choice("D_escending", null, !tab.SortAscending, () => tab.SetSort(tab.SortColumn, false)));
        menu.Items.Add(sort);

        menu.Items.Add(Item("R_efresh", "IconRefresh", command: tab.RefreshCommand, gesture: "F5"));
        if (tab.Main.UndoCommand.CanExecute(null))
            menu.Items.Add(Item(tab.Main.UndoText.Replace("Undo", "_Undo"), "IconUndo", command: tab.Main.UndoCommand, gesture: "Ctrl+Z"));

        if (tab.CanCreateHere())
        {
            menu.Items.Add(new Separator());
            var paste = Item("_Paste", "IconPaste", command: tab.PasteCommand, gesture: "Ctrl+V");
            paste.IsEnabled = ClipboardHasFiles();
            menu.Items.Add(paste);
            var create = Item("Ne_w", "IconNewFile");
            create.Items.Add(Item("_Folder", "IconNewFolder", command: tab.NewFolderCommand, gesture: "Ctrl+Shift+N"));
            create.Items.Add(new Separator());
            AddNewFileItems(create.Items, tab);
            menu.Items.Add(create);
        }

        menu.Items.Add(new Separator());
        var hidden = Choice("Show _hidden items", "IconHidden", tab.Main.ShowHidden, () => tab.Main.ShowHidden = !tab.Main.ShowHidden);
        hidden.InputGestureText = "Ctrl+H";
        menu.Items.Add(hidden);

        if (!tab.IsThisPc)
        {
            menu.Items.Add(Item("Copy as p_ath", "IconCopyPath", () => CopyText(tab, tab.CurrentPath)));
            menu.Items.Add(PinItem(tab.Main, [tab.CurrentPath]));
            menu.Items.Add(Item("P_roperties", "IconProperties", () => tab.ShowProperties([tab.CurrentPath])));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(MoreOptions(menu, nativeScreenPoint, extended => tab.OpenShellMenu(forSelection: false, extended),
            () => tab.ShowShellMenu(forSelection: false, (int)nativeScreenPoint.X, (int)nativeScreenPoint.Y), tab.ShowError));
        return menu;
    }

    /// <summary>Menu for a folder or drive in the navigation tree (null for headings).</summary>
    public static ContextMenu? ForTreeNode(MainViewModel main, TreeNodeViewModel node, Point nativeScreenPoint)
    {
        if (node.IsRecycleBin) return ForRecycleBin(main);
        if (!node.IsNavigable || node.IsPlaceholder) return null;
        string path = node.Path!;
        var menu = new ContextMenu();

        var open = Item("_Open", node.Icon, () => _ = main.SelectedTab?.NavigateAsync(path));
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(Item("Open in new _tab", "IconNewTab", () => main.OpenTab(path, activate: true)));

        if (path != Locations.ThisPc)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(PinItem(main, [path]));
            if (node.IsPinned)
            {
                foreach (var (label, step) in new[] { ("Move _up", -1), ("Move _down", +1) })
                {
                    var move = Item(label, (string?)null, () => main.Pins.Move(path, step));
                    move.IsEnabled = main.Pins.CanMove(path, step);
                    menu.Items.Add(move);
                }
            }
        }

        if (path != Locations.ThisPc)
        {
            menu.Items.Add(new Separator());
            var paste = Item("_Paste into folder", "IconPaste", () => _ = main.SelectedTab?.PasteIntoAsync(path));
            paste.IsEnabled = ClipboardHasFiles() && main.SelectedTab != null;
            menu.Items.Add(paste);
            menu.Items.Add(Item("Copy as p_ath", "IconCopyPath", () => CopyText(main.SelectedTab, path)));
            menu.Items.Add(Item("P_roperties", "IconProperties", () => main.SelectedTab?.ShowProperties([path])));
            menu.Items.Add(new Separator());
            menu.Items.Add(MoreOptions(menu, nativeScreenPoint,
                extended => ShellContextMenuService.OpenForItems(main.OwnerHandle, [path], extended, null),
                () =>
                {
                    try
                    {
                        ShellContextMenuService.ShowForItems(main.OwnerHandle, [path], (int)nativeScreenPoint.X, (int)nativeScreenPoint.Y, null);
                    }
                    catch (Exception ex)
                    {
                        main.ShowError("Couldn't show the menu: " + ex.Message);
                    }
                },
                main.ShowError));
        }
        return menu;
    }

    /// <summary>The views to choose from, for the toolbar's View button.</summary>
    public static ContextMenu ForView(TabViewModel tab)
    {
        var menu = new ContextMenu();
        AddViewItems(menu.Items, tab);
        return menu;
    }

    private static void AddViewItems(ItemCollection items, TabViewModel tab)
    {
        // Largest first, like Windows Explorer, with the keys that go with them.
        int number = 1;
        foreach (var view in ViewModes.All.Reverse())
        {
            var item = Choice(view.Label, view.IconKey, tab.ViewMode == view.Mode, () => tab.ViewMode = view.Mode);
            item.InputGestureText = $"Ctrl+Shift+{number++}";
            items.Add(item);
        }
    }

    /// <summary>Menu for a tab in the title bar.</summary>
    public static ContextMenu ForTab(TabViewModel tab)
    {
        var main = tab.Main;
        var menu = new ContextMenu();
        menu.Items.Add(Item("_Duplicate tab", "IconNewTab", () => main.DuplicateTab(tab)));
        var reopen = Item("_Reopen closed tab", "IconUndo", command: main.ReopenTabCommand, gesture: "Ctrl+Shift+T");
        reopen.IsEnabled = main.CanReopenTab;
        menu.Items.Add(reopen);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("_Close tab", (string?)null, () => main.CloseTabCommand.Execute(tab), gesture: tab == main.SelectedTab ? "Ctrl+W" : null));
        var others = Item("Close _other tabs", (string?)null, () => main.CloseOtherTabs(tab));
        others.IsEnabled = main.Tabs.Count > 1;
        menu.Items.Add(others);
        var right = Item("Close tabs to the ri_ght", (string?)null, () => main.CloseTabsToTheRight(tab));
        right.IsEnabled = main.Tabs.IndexOf(tab) < main.Tabs.Count - 1;
        menu.Items.Add(right);
        return menu;
    }

    private static ContextMenu ForRecycleBin(MainViewModel main)
    {
        var menu = new ContextMenu();
        var open = Item("_Open", (string?)null, () => OpenRecycleBin(main));
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        var empty = Item("_Empty Recycle Bin…", "IconDelete", () => RecycleBin.Empty(main.OwnerHandle));
        empty.IsEnabled = !RecycleBin.IsEmpty;
        menu.Items.Add(empty);
        return menu;
    }

    public static void OpenRecycleBin(MainViewModel main)
    {
        try
        {
            RecycleBin.Open();
        }
        catch (Exception ex)
        {
            main.ShowError("Couldn't open the Recycle Bin: " + ex.Message);
        }
    }

    /// <summary>The kinds of file that can be created, for the toolbar's New file button.</summary>
    public static ContextMenu ForNew(TabViewModel tab)
    {
        var menu = new ContextMenu();
        AddNewFileItems(menu.Items, tab);
        return menu;
    }

    private static async void AddNewFileItems(ItemCollection items, TabViewModel tab)
    {
        items.Add(TemplateItem(NewFileTemplates.Text));
        // Normally read long ago; otherwise the rest joins the open menu a moment later.
        foreach (var template in (await NewFileTemplates.LoadAsync()).Skip(1)) items.Add(TemplateItem(template));

        MenuItem TemplateItem(NewFileTemplate template) =>
            Item(template.TypeName.Replace("_", "__"), ShellIconService.GetGenericIcon("file" + template.Extension, isDirectory: false),
                () => _ = tab.NewFileAsync(template));
    }

    private static MenuItem PinItem(MainViewModel main, IReadOnlyList<string> folders) => folders.All(main.Pins.Contains)
        ? Item("Un_pin from Quick access", "IconPin", () => main.Pins.Unpin(folders))
        : Item("_Pin to Quick access", "IconPin", () => main.Pins.Pin(folders));

    /// <summary>Opens a menu at the mouse pointer, or (for the keyboard) at a point of the target.</summary>
    public static void Open(ContextMenu menu, UIElement target, Point? atTargetPoint = null)
    {
        menu.PlacementTarget = target;
        if (atTargetPoint is Point point)
        {
            menu.Placement = PlacementMode.Relative;
            menu.HorizontalOffset = point.X;
            menu.VerticalOffset = point.Y;
        }
        else
        {
            menu.Placement = PlacementMode.MousePoint;
        }
        menu.IsOpen = true;
    }

    /// <summary>Where the native menu should appear for a WPF point, in screen pixels.</summary>
    public static Point ToScreen(Visual visual, Point point) => visual.PointToScreen(point);

    // ---- Item helpers ------------------------------------------------------------------------

    /// <summary>
    /// "More options": the entries of the Windows context menu (Send to, Open with, 7-Zip...),
    /// read out when the submenu first opens and drawn like the rest of the menu. The last entry
    /// shows the classic Windows menu, for anything that can't be drawn this way.
    /// </summary>
    private static MenuItem MoreOptions(ContextMenu root, Point nativeScreenPoint, Func<bool, ShellMenuSession?> openSession,
        Action showClassicMenu, Action<string> showError)
    {
        // Shift while right-clicking shows extra Windows entries (like "Copy as path" on old systems).
        bool extended = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        ShellMenuSession? session = null;
        bool loaded = false;

        var more = Item("More _options", "IconMore");
        more.Items.Add(Placeholder());
        more.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != more || loaded) return;
            loaded = true;
            more.Items.Clear();
            try
            {
                session = openSession(extended);
                if (session != null) session.Error += message => showError("That didn't work: " + message);
            }
            catch (Exception ex)
            {
                showError("Couldn't read the Windows menu: " + ex.Message);
            }

            if (session != null) AddShellEntries(more, session, session.Items, nativeScreenPoint);
            if (more.Items.Count == 0) more.Items.Add(Placeholder("(No more options)"));

            more.Items.Add(new Separator());
            // Run after this menu has closed: the classic menu is modal and would open on top of it.
            more.Items.Add(Item("Show _classic menu", "IconMore", () =>
                Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Input, showClassicMenu)));
        };
        root.Closed += (_, _) => session?.CloseLater();
        return more;
    }

    private static void AddShellEntries(MenuItem parent, ShellMenuSession session, IReadOnlyList<ShellMenuEntry> entries, Point nativeScreenPoint)
    {
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                // No doubled or dangling separators.
                if (parent.Items.Count > 0 && parent.Items[^1] is not Separator) parent.Items.Add(new Separator());
                continue;
            }

            var item = Item(entry.Text, entry.Icon);
            item.InputGestureText = entry.Gesture;
            item.IsEnabled = entry.IsEnabled;
            item.IsChecked = entry.IsChecked;
            if (entry.IsDefault) item.FontWeight = FontWeights.SemiBold;

            if (entry.HasSubMenu)
            {
                bool loaded = false;
                item.Items.Add(Placeholder());
                item.SubmenuOpened += (_, e) =>
                {
                    if (e.OriginalSource != item || loaded) return;
                    loaded = true;
                    item.Items.Clear();
                    AddShellEntries(item, session, session.ReadSubMenu(entry), nativeScreenPoint);
                    if (item.Items.Count == 0) item.Items.Add(Placeholder("(Empty)"));
                };
            }
            else
            {
                item.Click += (_, _) => session.InvokeLater(entry, nativeScreenPoint);
            }
            parent.Items.Add(item);
        }
        while (parent.Items.Count > 0 && parent.Items[^1] is Separator) parent.Items.RemoveAt(parent.Items.Count - 1);
    }

    /// <summary>A greyed-out line; also what makes an unfilled submenu show its arrow.</summary>
    private static MenuItem Placeholder(string text = "Loading…") => new() { Header = text, IsEnabled = false };

    private static MenuItem Item(string header, string? iconKey, Action? action = null, ICommand? command = null, string? gesture = null) =>
        Item(header, iconKey != null ? Application.Current.TryFindResource(iconKey) as ImageSource : null, action, command, gesture);

    private static MenuItem Item(string header, ImageSource? icon, Action? action = null, ICommand? command = null, string? gesture = null)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? "",
            Icon = icon != null ? new Image { Source = icon, Width = 16, Height = 16 } : null,
        };
        if (command != null) item.Command = command;
        if (action != null) item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Choice(string header, string? iconKey, bool isChecked, Action action)
    {
        var item = Item(header, iconKey, action);
        item.IsChecked = isChecked;
        return item;
    }

    private static bool ClipboardHasFiles()
    {
        try
        {
            return Clipboard.ContainsFileDropList();
        }
        catch
        {
            return false;
        }
    }

    private static void CopyText(TabViewModel? tab, string path)
    {
        try
        {
            Clipboard.SetText($"\"{path}\"");
        }
        catch (Exception ex)
        {
            tab?.ShowError("Couldn't use the clipboard: " + ex.Message);
        }
    }
}
