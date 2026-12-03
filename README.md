# AeroExplorer

A Windows file explorer with a Frutiger Aero look: sky gradients, glass panels, glossy buttons, bubbles.
Built with WPF on .NET 10. It uses the real Windows shell for icons, thumbnails, the right-click menu, and
copy/move/delete (native progress and conflict dialogs, Recycle Bin, Explorer's undo).

## Run

```
dotnet run --project src/AeroExplorer
dotnet run --project src/AeroExplorer -- "C:\Users" --view icons
```

## Install (Start menu)

```
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Builds a Release copy into `%LocalAppData%\Programs\AeroExplorer` and adds an **AeroExplorer** Start menu
shortcut. Run it again after changing the code to update the installed copy (close the app first).
Remove it with `scripts\install.ps1 -Uninstall`. It needs the .NET 10 Desktop Runtime, which the SDK includes.

Settings (window size, last folder, view, hidden items) are stored in `%AppData%\AeroExplorer\settings.json`.

## Keyboard

| Keys | Action |
| --- | --- |
| Alt+Left / Alt+Right / Backspace | Back / Forward / Back |
| Alt+Up | Up one level |
| Enter | Open selected item |
| F5 | Refresh |
| Ctrl+L, Alt+D, F4 | Edit the address |
| Ctrl+F, Ctrl+E, F3 | Search this folder |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / Cut / Paste (works with Windows Explorer too) |
| Del / Shift+Del | Delete to Recycle Bin / delete permanently |
| F2 | Rename |
| Ctrl+Shift+N | New folder |
| Shift+F10, Menu key | Context menu |

## Layout

```
src/AeroExplorer/
  Themes/        Colors, vector icons and control styles (the whole Aero look)
  Views/         Backdrop, address bar, navigation pane, file list
  ViewModels/    MainViewModel (navigation, listing, file ops), item and tree-node view models
  Services/      Shell icons/thumbnails, file operations, context menu, clipboard, settings
  Controls/      VirtualizingWrapPanel for the Large icons view
  Interop/       P/Invoke and COM declarations
```
