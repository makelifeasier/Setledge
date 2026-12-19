using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Setledge;

internal sealed partial class DesktopSmoke
{
    private async Task ExerciseFloating(nint fixture, Point source, Point destination)
    {
        var profile = Directory.CreateTempSubdirectory("dropshelf-floating-smoke-");
        Process? process = null;
        try
        {
            string state = Path.Combine(profile.FullName, "shelf.json");
            File.WriteAllText(state, """{"version":1,"settings":{"dockEdge":"Left"},"pinned":[]}""");
            process = await LaunchIsolated(profile.FullName, "--show");
            nint shelf = FindShelfWindow(process.Id);
            var area = Screen.FromPoint(source).WorkingArea;
            Point title = await TitlePoint(shelf);
            await WindowGesture(shelf, title, new Point(area.Left + Math.Min(310, area.Width / 6), title.Y + 34));
            Program.Check(WindowRectangle(shelf).Left > area.Left + 64, "The real OLE test uses the movable floating shelf");
            await ClickText(shelf, "Keep open");

            string[] paths = CreateFiles(profile.FullName, "alpha.txt", "beta.txt");
            ShelfItem[] items = [new ShelfItem { Text = Program.Text }, new ShelfItem { Png = _png }, new ShelfItem { Paths = paths }];
            for (int index = 0; index < items.Length; index++)
            {
                var item = items[index];
                string kind = item.Text is not null ? "Unicode text" : item.Png is not null ? "PNG" : "two native files";
                nint panel = index == 0
                    ? await ControlMatching(shelf, (text, _) => text == "Files, text or images", "single empty drop area")
                    : ShelfList(shelf);
                await DropFixture(fixture, source, shelf, Center(WindowRectangle(panel)), item, "floating " + kind);
                var list = ShelfList(shelf);
                Program.Check(ShelfLists(shelf).Length == 1 && ListCount(list) == index + 1 &&
                    ReadPinned(state).Length == index, $"The same shelf stages {kind} without saving it");
                await ClickRowPin(shelf, list, index);
                Program.Check(ListCount(list) == index + 1 && Same(item, ReadPinned(state)[index]),
                    $"Pinning {kind} persists the original native entry without a duplicate");
                await RetrieveFixture(shelf, RowCenter(list, index), fixture, destination, item, kind);
            }
            var unified = ShelfList(shelf);
            await ClickRowPin(shelf, unified, 2);
            Program.Check(ReadPinned(state).Length == 2 && ListCount(unified) == 3, "Unpin keeps the file batch in the same list");
            // Deselect the row without clicking its content or touching the clipboard.
            var bounds = WindowRectangle(unified);
            await ClickPoint(shelf, new Point(bounds.Left + 20, bounds.Bottom - 20));
            await ClickText(shelf, "Clear temporary items");
            Program.Check(ListCount(unified) == 2 && ReadPinned(state).Length == 2 &&
                paths.All(File.Exists), "Clearing removes only temporary entries and keeps original files");
            await ClickText(shelf, "Undo delete");
            Program.Check(ListCount(unified) == 3 && ReadPinned(state).Length == 2, "Undo restores the batch as temporary");
            CloseIsolated(ref process);
            process = await LaunchIsolated(profile.FullName, "--show");
            shelf = FindShelfWindow(process.Id);
            await WaitFor(() => IsWindowVisible(shelf), "Shelf visible after restart");
            Program.Check(ShelfLists(shelf).Length == 1 && ListCount(ShelfList(shelf)) == 2 &&
                Same(items[0], ReadPinned(state)[0]) && Same(items[1], ReadPinned(state)[1]),
                "Only pinned entries return in the one list after restart");
        }
        catch
        {
            string errorLog = Path.Combine(profile.FullName, "errors.log");
            if (File.Exists(errorLog)) Console.WriteLine(File.ReadAllText(errorLog));
            throw;
        }
        finally
        {
            CloseIsolated(ref process);
            profile.Delete(recursive: true);
        }
    }

    private static async Task ClickRowPin(nint shelf, nint list, int index)
    {
        // The add button is 32 logical pixels wide. Use it to locate the row action at the current DPI.
        var scale = WindowRectangle(await FindPinButton(shelf)).Width / 32.0;
        var point = new Point(WindowRectangle(list).Right - (int)Math.Round(47 * scale), RowCenter(list, index).Y);
        await ClickPoint(shelf, point);
    }

    private async Task ExerciseCollections(nint fixture, Point source, Point destination)
    {
        var profile = Directory.CreateTempSubdirectory("dropshelf-collections-smoke-");
        Process? process = null;
        try
        {
            string state = Path.Combine(profile.FullName, "shelf.json");
            string collectionState = Path.Combine(profile.FullName, "collections.json");
            File.WriteAllText(state, """{"version":1,"settings":{"dockEdge":"Left"},"pinned":[]}""");
            string[] paths = CreateFiles(profile.FullName, "proposal.txt", "costs.txt", "brief.txt");
            process = await LaunchIsolated(profile.FullName, "--show");
            nint shelf = FindShelfWindow(process.Id);
            await ClickText(shelf, "Keep open");
            // A first drop should not require a name dialog. Try both entry points with an empty store.
            foreach (bool useTab in new[] { true, false })
            {
                var start = await ControlMatching(shelf, (text, _) => text == "Collections", "empty Collections tab");
                Point targetPoint = Center(WindowRectangle(start));
                if (!useTab)
                {
                    await OpenCollections(shelf, process.Id);
                    targetPoint = Center(WindowRectangle(shelf));
                }
                await DropFixture(fixture, source, shelf, targetPoint, new ShelfItem { Text = Program.Text },
                    useTab ? "first drop on the Collections tab" : "first drop in an empty collection pane");
                nint first = await ControlMatching(shelf, (_, kind) => kind.Contains("SysListView32"), "first collection list");
                await WaitFor(() => ListCount(first) == 1, "First drop creates a session group");
                Program.Check(!File.Exists(collectionState), "First drop does not persist private data without pinning");
                await RetrieveFixture(shelf, RowCenter(first, 0), fixture, destination, new ShelfItem { Text = Program.Text },
                    "first collection row");
                CloseIsolated(ref process);
                process = await LaunchIsolated(profile.FullName, "--show");
                shelf = FindShelfWindow(process.Id);
                await ClickText(shelf, "Keep open");
            }
            nint collection = await OpenCollections(shelf, process.Id);
            const string name = "Field notes · 采集";
            await NewCollection(collection, process.Id, name);
            await ClickText(collection, "Pin collection");
            await WaitFor(() => File.Exists(collectionState), "Pin a collection to disk");

            var slots = new (string Kind, ShelfItem Item)[]
            {
                ("Unicode", new ShelfItem { Text = Program.Text }),
                ("PNG", new ShelfItem { Png = _png }),
                ("first file batch", new ShelfItem { Paths = paths[..1] }),
                ("second file batch", new ShelfItem { Paths = paths[1..] })
            };
            for (int index = 0; index < slots.Length; index++)
            {
                var slot = slots[index];
                nint label = await ControlMatching(collection, (text, _) => text.EndsWith("Drop here", StringComparison.Ordinal), "drop area");
                await DropFixture(fixture, source, collection, Center(WindowRectangle(label)), slot.Item, "collection " + slot.Kind);
                int expected = index + (index == 3 ? 2 : 1);
                await WaitFor(() => ReadPinnedCollection(collectionState).Items.Count == expected, "Each collection drop saves distinct members");
            }

            var stored = ReadPinnedCollection(collectionState);
            Program.Check(stored.Name == name && stored.Pinned && Program.IsFixtureImage(stored.Items[1].Png) &&
                stored.Items[0].Text == Program.Text && stored.Items.Skip(2).SelectMany(item => item.Paths).SequenceEqual(paths),
                "Four OLE drops accumulate typed Unicode, PNG and three ordered file members in one pinned collection");

            nint list = await ControlMatching(collection, (_, windowClass) => windowClass.Contains("SysListView32", StringComparison.Ordinal), "collection item list");
            await CheckRowEditor(shelf, process.Id, RowCenter(list, 0));
            Program.Check(ReadPinnedCollection(collectionState).Items[0].Text == Program.Text,
                "Cancelling the collection editor keeps the original Unicode text");
            await SelectLastRow(list);
            await ClickText(collection, "Move up");
            string[] reordered = [paths[0], paths[2], paths[1]];
            Program.Check(ReadPinnedCollection(collectionState).Items.Skip(2).SelectMany(item => item.Paths).SequenceEqual(reordered),
                "Collection members reorder and persist");

            nint batch = await ControlMatching(collection, (text, _) => text == "Files", "Files transfer button");
            await RetrieveFixture(collection, Center(WindowRectangle(batch)), fixture, destination,
                new ShelfItem { Paths = reordered }, "ordered native collection file batch");
            SendMessageTimeout(list, 0x0100, (nint)Keys.Home, 0, 2, 200, out _);
            await Task.Delay(100);
            await RetrieveFixture(collection, RowCenter(list, 0), fixture, destination, slots[0].Item, "Unicode collection member");
            await RetrieveFixture(collection, RowCenter(list, 1), fixture, destination, slots[1].Item, "PNG collection member");

            await SelectLastRow(list);
            await ClickText(collection, "Remove item");
            Program.Check(File.Exists(paths[1]) && ReadPinnedCollection(collectionState).Items.Count == 4,
                "Removing a collection entry leaves its original file");
            await ClickText(collection, "Undo removal");
            Program.Check(ReadPinnedCollection(collectionState).Items.Skip(2).SelectMany(item => item.Paths).SequenceEqual(reordered),
                "Undo restores the pinned file in its original order");
            await ClickText(collection, "Remove item");

            SendMessageTimeout(list, 0x0100, (nint)Keys.Home, 0, 2, 200, out _);
            await Task.Delay(100);
            nint shelfTab = await ControlMatching(shelf, (text, _) => text == "Shelf", "Shelf tab");
            await DragWithinWindow(shelf, RowCenter(list, 0), Center(WindowRectangle(shelfTab)));
            await WaitFor(() => !IsWindowVisible(list), "Collection item dropped onto Shelf tab");
            nint temporary = await ControlMatching(shelf, (_, kind) => kind.Contains("SysListView32"), "temporary list");
            Program.Check(ListCount(temporary) == 1, "Dropping on Shelf adds one item and selects that page");
            await RetrieveFixture(shelf, RowCenter(temporary, 0), fixture, destination, slots[0].Item, "text transferred between tabs");

            nint collectionTab = await ControlMatching(shelf, (text, _) => text == "Collections", "Collections tab");
            await DragWithinWindow(shelf, RowCenter(temporary, 0), Center(WindowRectangle(collectionTab)));
            await WaitFor(() => IsWindowVisible(list) && ListCount(list) == 5, "Shelf item dropped onto Collections tab");
            Program.Check(ReadPinnedCollection(collectionState).Items.Last().Text == Program.Text,
                "In-app drag from Shelf to Collections preserves exact Unicode text");
            await NewCollection(collection, process.Id, "Temporary scratch");
            nint switcher = await ControlMatching(shelf, (_, kind) => kind.Contains("COMBOBOX", StringComparison.OrdinalIgnoreCase), "group picker");
            await ClickPoint(shelf, Center(WindowRectangle(switcher)));
            Program.Check(ControlMessage(switcher, 0x0157) != 0, "Collection picker opens on a real click");
            SendMessageTimeout(switcher, 0x014F, 0, 0, 2, 200, out _);
            SendMessageTimeout(switcher, 0x0100, (nint)Keys.Home, 0, 2, 200, out _);
            await WaitFor(() => ListCount(list) == 5, "Changing group restores the original members");
            CloseIsolated(ref process);
            process = await LaunchIsolated(profile.FullName, "--show", "--watch");
            shelf = FindShelfWindow(process.Id);
            await ClickText(shelf, "Keep open");
            collection = await OpenCollections(shelf, process.Id);
            nint picker = await ControlMatching(collection, (_, kind) => kind.Contains("COMBOBOX", StringComparison.OrdinalIgnoreCase),
                "collection picker");
            nint count = ControlMessage(picker, 0x0146); // CB_GETCOUNT
            Program.Check(count == 1 && ReadPinnedCollection(collectionState).Name == name,
                "Pinned collection reloads through the UI and the temporary collection does not");

            var narrow = WindowRectangle(shelf);
            var grip = new Point(narrow.Right - 3, narrow.Top + narrow.Height / 2);
            await WindowGesture(shelf, grip, new Point(grip.X + narrow.Width, grip.Y));
            var wide = WindowRectangle(shelf);
            nint groupRows = await ControlMatching(shelf, (_, kind) => kind.Contains("SysListView32"), "collection list after widening");
            var title = await FindPinButton(shelf);
            Program.Check(IsWindowVisible(title) && IsWindowVisible(groupRows) &&
                WindowRectangle(title).Right < WindowRectangle(groupRows).Left, "Widening reveals Shelf and Collections side by side");
            await DragWithinWindow(shelf, RowCenter(groupRows, 1), Center(WindowRectangle(title)));
            await WaitFor(() => ReadPinned(state).Length == 1, "Cross-pane drag from collection to the pin target");
            Program.Check(Program.IsFixtureImage(ReadPinned(state).Single().Png), "Cross-pane PNG keeps native pixels");
            nint target = await ControlMatching(shelf, (text, _) => text.EndsWith("Drop here", StringComparison.Ordinal), "collection drop zone");
            var shortcut = ShelfList(shelf);
            Program.Check(shortcut != groupRows && IsWindowVisible(shortcut) && ListCount(shortcut) == 1 &&
                WindowRectangle(shortcut).Left < WindowRectangle(groupRows).Left, "The return drag starts in the left shelf list");
            await DragWithinWindow(shelf, RowCenter(shortcut, 0), Center(WindowRectangle(target)));
            await WaitFor(() => ReadPinnedCollection(collectionState).Items.Count == 6, "Cross-pane drag from the shelf to the collection");
            Program.Check(Program.IsFixtureImage(ReadPinnedCollection(collectionState).Items.Last().Png),
                "Wide in-window return drag preserves PNG with detection enabled");
            await WindowGesture(shelf, new Point(wide.Right - 3, grip.Y), grip);
            Program.Check(IsWindowVisible(picker) != IsWindowVisible(title), "Narrowing returns to one page without closing the shelf");
        }
        catch
        {
            string errorLog = Path.Combine(profile.FullName, "errors.log");
            if (File.Exists(errorLog)) Console.WriteLine(File.ReadAllText(errorLog));
            throw;
        }
        finally
        {
            CloseIsolated(ref process);
            profile.Delete(recursive: true);
        }
    }

    private static string[] CreateFiles(string directory, params string[] names)
    {
        var paths = names.Select(name => Path.Combine(directory, name)).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "DropShelf isolated test data");
        return paths;
    }

    private async Task DropFixture(nint fixture, Point source, nint window, Point point, ShelfItem item, string name)
    {
        _payload = item;
        SetForegroundWindow(fixture);
        await BeginDrag(source, 9, fixture);
        await MoveAcross(Cursor.Position, point);
        await Task.Delay(85);
        ReleaseAt(window, source);
        await WaitFor(() => !_effects.IsEmpty, $"OLE accepts {name}");
        Program.Check(_effects.TryDequeue(out var result) && result == DragDropEffects.Copy, $"Native Copy for {name}");
    }

    private async Task RetrieveFixture(nint window, Point row, nint fixture, Point destination, ShelfItem item, string name)
    {
        SetForegroundWindow(window);
        await BeginDrag(row, 26, window);
        await MoveAcross(Cursor.Position, destination);
        await Task.Delay(95);
        ReleaseAt(fixture, row);
        await WaitFor(() => !_received.IsEmpty, $"Fixture receiver sees {name}");
        Program.Check(_received.TryDequeue(out var outgoing) && Same(item, outgoing), $"Native drag out preserves {name}");
    }

    private static async Task<nint> OpenCollections(nint shelf, int process)
    {
        SetForegroundWindow(shelf);
        var initial = WindowRectangle(shelf);
        await ClickText(shelf, "Collections");

        nint create = await ControlMatching(shelf, (text, _) => text == "New collection", "inline Collections");
        Program.Check(GetAncestor(create, 2) == shelf && FindOwnedWindow(process, IsCollectionsTitle) == 0 &&
            WindowRectangle(shelf) == initial, "Collections opens in the original shelf without changing its bounds");
        return shelf;
    }

    private static async Task DragWithinWindow(nint window, Point from, Point to)
    {
        SetForegroundWindow(window);
        await BeginDrag(from, 20, window);
        await MoveAcross(Cursor.Position, to);
        await Task.Delay(90);
        ReleaseAt(window, from);
    }

    private static async Task SelectLastRow(nint list)
    {
        // A plain mouse click copies. Drive the isolated list by keyboard to preserve the user's clipboard.
        SendMessageTimeout(list, 0x0100, (nint)Keys.End, 0, 2, 200, out _);
        await WaitFor(() =>
        {
            SendMessageTimeout(list, 0x100C, -1, 2, 2, 200, out var selected);
            return (int)selected == ListCount(list) - 1;
        }, "Keyboard selects the final collection row");
    }

    private static async Task NewCollection(nint collection, int process, string name)
    {
        await ClickText(collection, "New collection");
        nint dialog = 0;
        await WaitFor(() => (dialog = FindOwnedWindow(process, title => title == "New collection")) != 0 &&
            IsWindowVisible(dialog), "Open new-collection dialog");
        nint input = await ControlMatching(dialog, (_, kind) => kind.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase), "collection name entry");
        SendMessageTimeout(dialog: input, message: 0x000C, wParam: 0, text: name, flags: 2, timeout: 200, result: out _);
        SetForegroundWindow(dialog);
        await Task.Delay(140);
        await ClickText(dialog, "Create");
        await WaitFor(() => !IsWindowVisible(dialog), "Name dialog dismissed after creating collection");
    }

    private static ShelfCollection ReadPinnedCollection(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("groups")[0].Deserialize<ShelfCollection>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static async Task ClickText(nint root, string caption)
    {
        nint control = await ControlMatching(root, (text, _) => text == caption, caption);
        await ClickPoint(root, Center(WindowRectangle(control)));
    }

    private static async Task ClickPoint(nint root, Point point)
    {
        Move(point);
        await Task.Delay(55);
        if (!CursorIsOver(root)) await Task.Delay(200);
        if (!CursorIsOver(root))
        {
            nint hit = WindowFromPoint(Cursor.Position);
            nint actual = GetAncestor(hit, 2);
            var expectedTitle = new StringBuilder(128);
            var actualTitle = new StringBuilder(128);
            GetWindowText(root, expectedTitle, expectedTitle.Capacity);
            GetWindowText(actual, actualTitle, actualTitle.Capacity);
            throw new InvalidOperationException($"Click {point} expected {root:X} {expectedTitle}/{WindowRectangle(root)}; hit {hit:X} parent {actual:X} {actualTitle}/{WindowRectangle(actual)}; foreground {GetForegroundWindow():X}.");
        }
        SendMouse(2);
        await Task.Delay(25);
        ReleaseMouse();
        await Task.Delay(120);
    }

    private static async Task<nint> ControlMatching(nint root, Func<string, string, bool> accepts, string name)
    {
        nint found = 0;
        await WaitFor(() =>
        {
            EnumChildWindows(root, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                var text = new StringBuilder(256);
                var kind = new StringBuilder(128);
                SendMessageTimeout(child, 0x000D, text.Capacity, text, 2, 200, out _);
                GetClassName(child, kind, kind.Capacity);
                if (!accepts(text.ToString(), kind.ToString())) return true;
                found = child;
                return false;
            }, 0);
            return found != 0;
        }, $"Find live {name} control");
        return found;
    }

    private static nint ControlMessage(nint control, int message)
    {
        SendMessageTimeout(control, message, 0, 0, 2, 200, out nint result);
        return result;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint dialog, int message, nint wParam, string text, uint flags, uint timeout, out nint result);
}
