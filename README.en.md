# Setledge · Drop files now. Drag them into another app later.

[简体中文](README.md) · [Leave a message](https://github.com/makelifeasier/Setledge/discussions/1) · [mklfesr@outlook.com](mailto:mklfesr@outlook.com)

Drop a screenshot, a paragraph of text and a handful of files on the edge of your screen. Switch windows at your own pace, then drag each item where it belongs. Select several files together or pin a collection for tomorrow.

[**Download the portable Windows 10/11 x64 ZIP**](https://github.com/makelifeasier/Setledge/releases/latest/download/Setledge-2.3.0-win-x64-portable.zip) · [Checksums and source](https://github.com/makelifeasier/Setledge/releases/latest)

## Getting started

1. Extract the entire portable ZIP and run **Setledge.exe**. The self-contained ZIP includes the desktop runtime. The smaller runtime-required ZIP uses .NET 10 Desktop Runtime x64.
2. Start a drag to reveal **Drop here** at the screen edge. Drop immediately to stage the item, or hold over the strip to open the full shelf. Click the quiet edge tab to open the full shelf. While dragging, the strip keeps accepting the drop after the shelf expands, until you move off the strip. The panel fades in place so its drop area stays under the pointer. **Ctrl+Shift+Y** opens it from the keyboard. When another program already owns that shortcut, Setledge tries **Ctrl+Shift+U**. The tray icon also opens it.
3. Drop onto **Temporary shelf** for the session or **Shortcuts** to keep the item after restart. A dropped file stays at its source path.
4. Click a row to copy its native contents, right-click to edit, or hover to preview. Drag a row out to transfer it. Use Ctrl or Shift to select several rows of one type. Files transfer together as native files. Text transfers as native Unicode text. Use **Paste** to paste into the previously active application.
5. Use a row's delete action or the **Delete** toolbar button. **Undo** restores the last removal. The item's original file remains in place.
6. Drag the **Setledge** title to move the window. Drag any edge or corner to resize it. Release it near the left or right work-area edge to dock. Floating placement and size are remembered for each display.
7. Click **Collections**, create a named collection, and drop into it as you gather items. Reorder or remove members before delivery. Drag **Files** to send the ordered file batch or **Text** to send the text batch. Drag each image row individually. Pin the collection to open it after a restart.
8. Open **Settings** to change the display font, theme, edge, drop-strip timing, startup, tray, or default drop effect.

File drag-out requests Copy by default. Shift requests Move for temporary files, while Ctrl requests Copy. The receiving application determines the final effect. Shortcuts always request Copy. Temporary items clear on exit. A successful drag starts or renews a two-minute shelf retention period for the transferred temporary items.

## Data and migration

Setledge continues to use **%LOCALAPPDATA%\DropShelf.Native**, the profile used by the previous Windows release. Existing shortcuts, pinned collections, settings, and the login-start preference carry over. Close the previous release before starting Setledge. Legacy DropShelf data stays in place, and the first launch still imports legacy shortcuts and preferences if no current profile exists. The local profile stores pinned content, full file paths, and window geometry. Pinned collections use a separate collections.json. Unpinned collections live for the current session. To run with a separate test profile, pass `--data-dir <folder> --show`. Add `--watch` to enable drag detection in the isolated instance.

## Build

Use the .NET 10 SDK from PowerShell.

```powershell
dotnet test .\Setledge.slnx -c Release
.\Publish.ps1 -OutputDirectory .\artifacts\windows-native
```

Setledge is distributed under the MIT license. See THIRD_PARTY_NOTICES.md for its origins. The native app uses .NET and Windows Forms. The self-contained package also includes Microsoft runtime binaries and their third-party notices.
