# Setledge · Drop files now. Drag them into another app later.

[简体中文](https://github.com/makelifeasier/Setledge/blob/v2.4.2/README.md) · [Leave a message](https://github.com/makelifeasier/Setledge/discussions/1) · [mklfesr@outlook.com](mailto:mklfesr@outlook.com)

Drop a screenshot, a paragraph of text and a handful of files on the edge of your screen. Switch windows at your own pace, then drag each item where it belongs. Select several files together or pin a collection for tomorrow.

[**Download Setledge 2.4.2 for Windows 10/11 x64 (portable ZIP)**](https://github.com/makelifeasier/Setledge/releases/download/v2.4.2/Setledge-2.4.2-win-x64-portable.zip) · [Checksums and source](https://github.com/makelifeasier/Setledge/releases/tag/v2.4.2)

## Getting started

1. Extract the entire portable ZIP and run **Setledge.exe**. The self-contained ZIP includes the desktop runtime. The smaller runtime-required ZIP uses .NET 10 Desktop Runtime x64.
2. Start a drag to reveal **Drop here** at the screen edge. Drop immediately to stage the item, or hold over the strip to open the full shelf. Click the quiet edge tab to open the full shelf. While dragging, the strip keeps accepting the drop after the shelf expands, until you move off the strip. The panel fades in place so its drop area stays under the pointer. **Ctrl+Shift+Y** opens it from the keyboard. When another program already owns that shortcut, Setledge tries **Ctrl+Shift+U**. The tray icon also opens it.
3. Drop anywhere in the **Shelf** list for the current session. Click the pin on a row to keep it after restart. Pinned rows appear first in the same list. Click again to unpin. To pin immediately, drop onto **+** beside Search. Clicking **+** opens the file and folder picker menu. A dropped file stays at its source path.
4. Click a row to copy its original contents, right-click to edit, or hover to preview. Drag a row out to transfer it. On the shelf, use Ctrl or Shift to select several rows. Use **Ctrl+P** to pin or unpin the selection. Select rows of one type to transfer them together. Files transfer together as native files. Text transfers as Unicode text. Use the paste icon or **Ctrl+Enter** to paste into the previously active app.
5. Click **×** on a row to remove it. **Ctrl+Z** or the undo arrow restores the last removal in the active view. To remove several shelf items, select them and press **Delete**. When nothing is selected and search is clear, the bottom trash icon clears temporary items only. Removing a file reference leaves the original file in place.
6. Drag the **Setledge** title to move the window. Drag any edge or corner to resize it. Release it near the left or right work-area edge to dock. Setledge remembers the position and size for each display and adjusts the window when the monitor layout, scaling or work area changes.
7. **Shelf** and **Collections** share one window. Switch with **Ctrl+1**, **Ctrl+2** or **Ctrl+Tab**. Drag onto a tab to send items to that view. Widen the window to see both views and drag directly between them.
8. Drop on **Collections** to start your first group or add to the current group. Use **New collection** to make another. Pin a group to keep it after restart. Reorder members with the arrows, then drag **Files** to send the ordered file batch or **Text** for a text batch. Drag each image row individually.
9. Use the sliders icon for **Settings**. Change the font, theme, screen edge, drop-strip timing, login startup, tray icon or default drop effect.

File drag-out requests Copy by default. Shift requests Move for temporary files, while Ctrl requests Copy. The receiving application determines the final effect. Pinned files always request Copy. Temporary items clear on exit. A successful drag starts or renews a two-minute shelf retention period for the transferred temporary items.

## Data and migration

Setledge continues to use **%LOCALAPPDATA%\DropShelf.Native**, the profile used by the previous Windows release. Existing shortcuts, pinned collections, settings, and the login-start preference carry over. Close the previous release before starting Setledge. Legacy DropShelf data stays in place, and the first launch still imports legacy shortcuts and preferences if no current profile exists. The local profile stores pinned content, full file paths, and window geometry. Pinned collections use a separate collections.json. Unpinned collections live for the current session. To run with a separate test profile, pass `--data-dir <folder> --show`. Add `--watch` to enable drag detection in the isolated instance.

## Build

Use the .NET 10 SDK from PowerShell.

```powershell
dotnet test .\Setledge.slnx -c Release
.\Publish.ps1 -OutputDirectory .\artifacts\windows-native
```

Setledge is distributed under the MIT license. See THIRD_PARTY_NOTICES.md for its origins. The native app uses .NET and Windows Forms. The self-contained package also includes Microsoft runtime binaries and their third-party notices.
