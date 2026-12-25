<p align="center">
  <img src="docs/logo.png" alt="AeroExplorer logo" width="128">
</p>

<h1 align="center">AeroExplorer</h1>

<p align="center">
  A Windows file explorer with a Frutiger Aero look: sky gradients, glass panels, glossy buttons, bubbles.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows%2011-0078D4" alt="Windows 11">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/UI-WPF-5C2D91" alt="WPF">
  <img src="https://img.shields.io/badge/version-0.1.0-2EA44F" alt="Version 0.1.0">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-yellow" alt="MIT license"></a>
</p>

![AeroExplorer searching every subfolder of a folder, shown as Large icons with thumbnails](docs/screenshot-search.png)

It isn't a skin over a toy file browser: AeroExplorer uses the real Windows shell for icons, thumbnails,
the right-click menu and copy/move/delete, so you get native progress and conflict dialogs and the Recycle Bin,
all wrapped in Aero styling.

## Screenshots

| Details view with search in subfolders | Aero context menu |
| --- | --- |
| ![Details view listing search matches with a Folder column](docs/screenshot-details.png) | ![Aero-styled right-click menu on an image](docs/screenshot-menu.png) |

| Night sky | This PC |
| --- | --- |
| ![The same window with the night theme: dark glass under a starry sky](docs/screenshot-night.png) | ![Drives on This PC with bars showing how full they are](docs/screenshot-drives.png) |

<p align="center">
  <img src="docs/screenshot-props.png" alt="Aero Properties window for a folder" width="420">
  <br><em>Properties window, with the folder's size counted live</em>
</p>

## Requirements

- Windows 11 (Windows 10 should work too, but is untested)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build (the installed app only needs
  the .NET 10 Desktop Runtime)

## Build and run

```
git clone https://github.com/abdoOmar01/file-explorer.git
cd file-explorer
dotnet build
```

Then start it, optionally with folders to open and a view:

```
dotnet run --project src/AeroExplorer
dotnet run --project src/AeroExplorer -- "C:\Users" --view icons
dotnet run --project src/AeroExplorer -- "C:\Users" "D:\Projects"    # each folder opens in its own tab
```

`--view` takes `details`, `list`, `small`, `medium`, `large` (or `icons`) and `extralarge`.

## Features

- **Aero folder icons** drawn by the app: glossy golden folders with a glass front, plus emblems for
  Desktop, Downloads, Documents, Pictures, Music and Videos. Windows' own icons are left untouched.
- **Tabs** in the title bar. Middle-click a folder (or use "Open in new tab") to open it in a background tab;
  middle-click a tab to close it. Drag tabs to reorder them, or right-click one to duplicate it, close the
  others or those to its right, or reopen a closed one. Open tabs are restored next time.
- **Six views**: Details, List, Small, Medium, Large and Extra large icons, from the View button or the
  right-click menu. Ctrl+mouse wheel steps through them, keeping your selection and your place in the folder.
- **Drives on This PC** show their free space and a glossy bar of the space in use, which turns red from 90% full
  (in Medium, Large and Extra large icons).
- **ZIP files**: "Compress to ZIP" and "Extract here" in the right-click menu, with progress and Cancel.
  Nothing that exists is ever replaced, a cancelled job leaves nothing behind, and files from a downloaded ZIP
  keep Windows' "from the internet" mark. Password-protected ZIPs and other archive types need another program.
- **Undo** (Ctrl+Z) for renames, moves, copies, new items, ZIP files made or extracted, and files sent to the
  Recycle Bin. Undoing a copy or a ZIP sends what it made to the Recycle Bin. Replaced files, permanent deletes and commands from the Windows menu
  can't be undone here.
- **New files** from the toolbar or the right-click menu: text documents and the types Windows' own New menu
  offers.
- **Quick access**: pin folders from the right-click menu or by dropping them on the heading, then move them up
  or down. They're the app's own list; Windows Explorer's isn't changed.
- **Remembers how you look at each folder**: view and sort order for the 500 folders used most recently.
- **Stays up to date**: drives appear and disappear as they're plugged in and removed, and folders made by
  other programs show up in the list and the tree.
- **Recycle Bin** in the sidebar opens in Windows Explorer; right-click it to empty it.
- **Drag and drop** between the file list, folders, the navigation tree, the address bar segments and tabs
  (hover a tab to switch to it), and to/from Windows Explorer and the desktop. Same drive moves, another
  drive copies; hold Ctrl to copy or Shift to move.
- **Drag-select**: drag across empty space (or beside the names in Details) to select with a rubber band;
  hold Ctrl to add to the selection. The list scrolls when you reach the edge.
- **Search in subfolders**: typing in the search box filters the folder at once, then also searches every
  subfolder below it. Matches from subfolders show their folder (a Folder column in Details, the full path
  as a tooltip in the other views), and "Open file location" jumps to them. `*` and `?` work as wildcards
  (`*.txt`, `report?.pdf`). Esc or the X in the box clears the search.
- **Type to select**: type the start of a name in the file list or the navigation tree to jump to it;
  type the same letter again to step through the names starting with it.
- **Aero context menus** with Open in new tab, Open with, Copy as path, Properties and more.
  **More options** shows the full Windows menu (Send to, 7-Zip, Give access to...) in the same Aero style;
  its last entry, **Show classic menu**, opens the Windows menu itself. Hold Shift while right-clicking for
  the extra entries Windows hides.
- **Aero Properties window** for files, folders (size and contents counted live), several items at once and
  drives (used and free space as a ring). Read-only and Hidden can be changed there; **More properties…**
  opens the Windows dialog for security, details and previous versions.
- **Night sky** (gear button, top right): a dark theme with stars. It switches at once, open windows included.
  Windows' own dialogs and the classic menu keep their usual look.
- **Glass window** (gear button, top right): the window turns see-through so the desktop and other windows
  show through it, with a transparency slider and an optional frosted blur. Switching glass on or off
  reopens the window (tabs are kept); while it's on, the window has square corners and no system shadow.

## Install (Start menu)

```
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Builds a Release copy into `%LocalAppData%\Programs\AeroExplorer` and adds an **AeroExplorer** Start menu
shortcut. Run it again after changing the code to update the installed copy (close the app first).
Remove it with `scripts\install.ps1 -Uninstall`. It needs the .NET 10 Desktop Runtime, which the SDK includes.

Settings (window size, open tabs, views, pinned folders, hidden items, night sky, glass) are stored in
`%AppData%\AeroExplorer\settings.json`. Unexpected errors are logged to `%LocalAppData%\AeroExplorer\errors.log`.

## Keyboard

| Keys | Action |
| --- | --- |
| Alt+Left / Alt+Right / Backspace | Back / Forward / Back (the side buttons of a mouse work too) |
| Alt+Up | Up one level |
| Enter | Open selected item |
| F5 | Refresh |
| Ctrl+L, Alt+D, F4 | Edit the address |
| Ctrl+F, Ctrl+E, F3 | Search this folder and its subfolders |
| Type a name | Jump to it in the list or tree |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / Cut / Paste (works with Windows Explorer too) |
| Del / Shift+Del | Delete to Recycle Bin / delete permanently |
| Ctrl+Z | Undo |
| F2 | Rename |
| Ctrl+Shift+N | New folder |
| Ctrl+H | Show or stop showing hidden items (also the eye button) |
| Shift+F10, Menu key | Context menu |
| Alt+Enter | Properties |
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | New tab / close tab / reopen closed tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+1 to Ctrl+8, Ctrl+9 | Go to tab 1 to 8, last tab |
| Ctrl+Shift+1 to Ctrl+Shift+6 | Extra large, Large, Medium, Small icons, List, Details |
| Ctrl+mouse wheel | Next larger or smaller view |
| Esc while dragging a tab | Put it back |

## Project layout

Built with WPF and [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet).

```
src/AeroExplorer/
  Themes/        Colors, vector icons and control styles (the whole Aero look)
  Views/         Backdrop, address bar, navigation pane, file list, Aero menus, Properties window,
                 drag & drop, type-to-select, glass
  ViewModels/    MainViewModel (tabs, tree, settings), TabViewModel (navigation, listing, file ops),
                 item and tree-node view models
  Services/      Shell icons/thumbnails, folder icons, file operations, ZIP files, search, drop rules,
                 the Windows context menu, clipboard, settings
  Controls/      VirtualizingWrapPanel (icon views and List), TabStripPanel (tab sizing)
  Interop/       P/Invoke and COM declarations
```

## License

[MIT](LICENSE)
