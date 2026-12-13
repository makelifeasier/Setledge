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
                await DropFixture(fixture, source, shelf, await ShortcutsDropPoint(shelf), item, "floating " + kind);
                Program.Check(Same(item, ReadPinned(state)[index]), $"Floating shelf keeps {kind}");
                await RetrieveFixture(shelf, RowCenter(ShortcutsList(shelf), index), fixture, destination, item, kind);
            }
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
                nint label = await ControlMatching(collection, (text, _) => text.StartsWith("Drop files, text, or images", StringComparison.Ordinal), "drop area");
                await DropFixture(fixture, source, collection, Center(WindowRectangle(label)), slot.Item, "collection " + slot.Kind);
                int expected = index + (index == 3 ? 2 : 1);
                await WaitFor(() => ReadPinnedCollection(collectionState).Items.Count == expected, "Each collection drop saves distinct members");
            }

            var stored = ReadPinnedCollection(collectionState);
            Program.Check(stored.Name == name && stored.Pinned && Program.IsFixtureImage(stored.Items[1].Png) &&
                stored.Items[0].Text == Program.Text && stored.Items.Skip(2).SelectMany(item => item.Paths).SequenceEqual(paths),
                "Four OLE drops accumulate typed Unicode, PNG and three ordered file members in one pinned collection");

            nint list = await ControlMatching(collection, (_, windowClass) => windowClass.Contains("SysListView32", StringComparison.Ordinal), "collection item list");
            await ClickPoint(collection, RowCenter(list, 4));
            await ClickText(collection, "Move up");
            string[] reordered = [paths[0], paths[2], paths[1]];
            Program.Check(ReadPinnedCollection(collectionState).Items.Skip(2).SelectMany(item => item.Paths).SequenceEqual(reordered),
                "Collection members reorder and persist");

            nint batch = await ControlMatching(collection, (text, _) => text == "Files", "Files transfer button");
            await RetrieveFixture(collection, Center(WindowRectangle(batch)), fixture, destination,
                new ShelfItem { Paths = reordered }, "ordered native collection file batch");
            await RetrieveFixture(collection, RowCenter(list, 0), fixture, destination, slots[0].Item, "Unicode collection member");
            await RetrieveFixture(collection, RowCenter(list, 1), fixture, destination, slots[1].Item, "PNG collection member");

            await ClickPoint(collection, RowCenter(list, 4));
            await ClickText(collection, "Remove item");
            Program.Check(File.Exists(paths[1]) && ReadPinnedCollection(collectionState).Items.Count == 4,
                "Removing a collection entry leaves its original file");

            await NewCollection(collection, process.Id, "Temporary scratch");
            CloseIsolated(ref process);
            process = await LaunchIsolated(profile.FullName, "--show");
            shelf = FindShelfWindow(process.Id);
            collection = await OpenCollections(shelf, process.Id);
            nint picker = await ControlMatching(collection, (_, kind) => kind.Contains("COMBOBOX", StringComparison.OrdinalIgnoreCase),
                "collection picker");
            nint count = ControlMessage(picker, 0x0146); // CB_GETCOUNT
            Program.Check(count == 1 && ReadPinnedCollection(collectionState).Name == name,
                "Pinned collection reloads through the UI and the temporary collection does not");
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
        nint button = await ControlMatching(shelf, (text, _) => text == "Collections", "Collections");
        Point at = Center(WindowRectangle(button));
        Move(at);
        await Task.Delay(75);
        nint hit = WindowFromPoint(Cursor.Position);
        var hitText = new StringBuilder(128);
        var hitClass = new StringBuilder(128);
        SendMessageTimeout(hit, 0x000D, hitText.Capacity, hitText, 2, 200, out _);
        GetClassName(hit, hitClass, hitClass.Capacity);
        Console.WriteLine($"Collection button {button:X} hit {hit:X}; shelf {shelf:X}; button={WindowRectangle(button)} hitBounds={WindowRectangle(hit)} hitText={hitText} hitClass={hitClass} cursor={Cursor.Position}; foreground={GetForegroundWindow():X}");
        await ClickPoint(shelf, at);
        nint collection = 0;
        if (hit != button)
        {
            var directResult = ControlMessage(button, 0x00F5); // BM_CLICK, diagnostic only.
            await Task.Delay(300);
            var opened = FindOwnedWindow(process, IsCollectionsTitle);
            if (opened != 0)
                throw new InvalidOperationException($"Physical button click is obscured. Diagnostic BM_CLICK({directResult}) opened HWND {opened:X}.");
        }
        try
        {
            await WaitFor(() => (collection = FindOwnedWindow(process, IsCollectionsTitle)) != 0 &&
                IsWindowVisible(collection), "Open modeless Collections window");
        }
        catch (TimeoutException)
        {
            EnumWindows((candidate, _) =>
            {
                GetWindowThreadProcessId(candidate, out var owner);
                if (owner == (uint)process)
                {
                    var title = new StringBuilder(128);
                    GetWindowText(candidate, title, title.Capacity);
                    Console.WriteLine($"Candidate HWND {candidate:X} visible={IsWindowVisible(candidate)} title={title}");
                }
                return true;
            }, 0);
            throw;
        }
        return collection;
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
