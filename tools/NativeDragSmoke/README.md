# Native drag smoke test

Run the local format checks on Windows with the .NET 10 SDK. This checks OLE file lists, Unicode text, the Windows PNG and bitmap formats, a Chromium-style indexed image stream, registered URL fallback, and drag probe registration.

```powershell
dotnet run --project .\tools\NativeDragSmoke -c Release
```

Pass a built Setledge executable to also run the interactive checks. The test moves the real pointer and presses Escape, so run it on an idle desktop. It starts a separate shelf instance with a disposable profile and writes two disposable source files. It does not read or write your clipboard, change the installed shelf’s settings, or terminate an already running shelf.

```powershell
dotnet build .\src\Setledge -c Release
dotnet run --project .\tools\NativeDragSmoke -c Release -- .\src\Setledge\bin\Release\net10.0-windows\Setledge.exe
```

The interactive test covers shelf auto-open from a Windows OLE drag, Escape cancellation, and dragging Unicode text, a PNG, and a two-file group into and back out of the shelf. Close other drag-triggered overlays for repeatable results. The virtual browser payload is modeled from the Windows file descriptor and contents formats and checked locally.

The optional second argument runs a drag from real Chrome as well. It uses a temporary Chrome profile and a local page with an embedded PNG.

```powershell
dotnet run --project .\tools\NativeDragSmoke -c Release -- .\src\Setledge\bin\Release\net10.0-windows\Setledge.exe "C:\Program Files\Google\Chrome\Application\chrome.exe"
```

To verify the dock fade, add `--motion`. It samples opacity and checks that the live native drop window holds its position and size while revealing and retracting. It also attempts a Unicode drop before the reveal settles and verifies that the receiving process gets the original text. Reported times are desktop window observations, with the starting timestamp taken immediately before the fixture's OLE loop. They do not measure display presentation or reliably resolve every frame. The fixture respects the current Windows client-area animation setting.

```powershell
dotnet run --project .\tools\NativeDragSmoke -c Release -- .\src\Setledge\bin\Release\net10.0-windows\Setledge.exe --motion
```

## Workspace checks

Run the placement and edge commands separately in an interactive Windows desktop session. Each starts and closes only its own application processes in an isolated profile and uses physical screen coordinates through Windows mouse input. Leave the fixture windows unobstructed and avoid moving the pointer during a run.

```powershell
dotnet run --project .\tools\NativeDragSmoke -c Release -- <candidate-exe> --placement
dotnet run --project .\tools\NativeDragSmoke -c Release -- <candidate-exe> --edge
dotnet run --project .\tools\NativeDragSmoke -c Release -- <candidate-exe> --items
dotnet run --project .\tools\NativeDragSmoke -c Release -- <candidate-exe> --floating
dotnet run --project .\tools\NativeDragSmoke -c Release -- <candidate-exe> --collections
```

Placement checks title drag, all eight resize directions, left/right docking, two restarts, and legacy pinned data. The edge check expects a narrow default rail to reveal a native Copy target before the full shelf, then stages and retrieves Unicode, PNG, and files. It also checks real dormant-rail click, a stationary native drop after expansion, continuation of the same OLE gesture from rail to shelf, and Escape cancellation. The usual drag/Chrome test follows the rail to the expanded shelf if the candidate implements a two-stage reveal.

The `--items` mode performs a real right-click to open the item editor, cancels it, and then verifies a visible hover preview without accessing the clipboard.

The additional `--floating` mode undocks the shelf with the mouse and drops Unicode, PNG and a native file batch onto the same list. It clicks each row pin, checks native drag-out, unpins the files, clears temporary items, undoes and verifies the remaining pins after restart. The edge, motion and browser scenarios also check direct pinning via the + button. `--collections` exercises the compact tabs and the wide split view in a single top-level window. It covers first drop, naming and pinning, successive transfers, the editor, reordering, batch drag-out, remove and undo, session-only versus pinned state after restart, and drag in both directions with detection enabled in split view. Both modes isolate their own data.
