using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Setledge;

internal sealed partial class DesktopSmoke
{
    private async Task ExercisePlacement()
    {
        var profile = Directory.CreateTempSubdirectory("dropshelf-placement-smoke-");
        Process? shelf = null;
        try
        {
            string state = Path.Combine(profile.FullName, "shelf.json");
            const string legacyText = "2.0.1 pinned content · 旧版";
            File.WriteAllText(state, JsonSerializer.Serialize(new
            {
                version = 1, settings = new { dockEdge = "Left" },
                pinned = new[] { new { id = Guid.NewGuid(), text = legacyText, pinned = true } }
            }));
            shelf = await LaunchIsolated(profile.FullName, "--show");
            nint window = FindShelfWindow(shelf.Id);
            await WaitFor(() => IsWindowVisible(window), "Shelf visible at first launch");
            var area = Screen.FromRectangle(WindowRectangle(window)).WorkingArea;
            var original = WindowRectangle(window);
            Program.Check(Math.Abs(original.Left - area.Left) <= 2, "2.0.1 profile opens at its saved left dock");

            Point title = await TitlePoint(window);
            await WindowGesture(window, title, new Point(area.Left + area.Width / 3, title.Y - 30));
            var floating = WindowRectangle(window);
            Program.Check(floating.Left > area.Left + 72 && floating.Right < area.Right - 45 &&
                floating.Size == original.Size, "Real title drag detaches the docked shelf without changing size");

            (string Name, int X, int Y, bool Grow)[] grips =
            [
                ("left", -1, 0, true), ("right", 1, 0, true),
                ("top", 0, -1, true), ("bottom", 0, 1, true),
                ("top-left", -1, -1, false), ("top-right", 1, -1, false),
                ("bottom-left", -1, 1, false), ("bottom-right", 1, 1, false)
            ];
            foreach (var grip in grips)
                await ExerciseResize(window, grip.Name, grip.X, grip.Y, grip.Grow);

            // Leave a deliberate size delta after the symmetric eight-grip matrix.
            await ExerciseResize(window, "bottom-right persistence", 1, 1, true);
            var expectedFloating = WindowRectangle(window);
            Program.Check(expectedFloating.Size != original.Size && expectedFloating.Location != original.Location,
                "Floating shelf has a distinct position and size to persist");
            await Task.Delay(200);
            CloseIsolated(ref shelf);

            shelf = await LaunchIsolated(profile.FullName, "--show");
            window = FindShelfWindow(shelf.Id);
            await WaitFor(() => IsWindowVisible(window), "Floating shelf visible after restart");
            Program.Check(NearRectangle(WindowRectangle(window), expectedFloating), "Floating coordinates and size survive restart");
            Program.Check(ReadPinned(state).Single().Text == legacyText, "2.0.1 pinned data survives placement migration");

            title = await TitlePoint(window);
            // Position the pane near the edge without invoking the OS snap gesture with the cursor.
            int rightMove = area.Right - WindowRectangle(window).Right - 4;
            await WindowGesture(window, title, new Point(title.X + rightMove, title.Y));
            var dockedRight = WindowRectangle(window);
            Program.Check(Math.Abs(dockedRight.Right - area.Right) <= 2, "Releasing title at the right work-area edge snaps the shelf");
            int lift = Math.Min(132, dockedRight.Top - area.Top - 4);
            Program.Check(lift >= 20, $"Right dock has vertical space for an upward title drag (window {dockedRight}, work area {area})");
            title = await TitlePoint(window);
            await WindowGesture(window, title, new Point(title.X, title.Y - lift));
            var raisedRight = WindowRectangle(window);
            Program.Check(Math.Abs(raisedRight.Top - (dockedRight.Top - lift)) <= 6 &&
                Math.Abs(raisedRight.Right - area.Right) <= 2,
                $"Real title drag moves the right-docked shelf upward ({dockedRight.Top} → {raisedRight.Top})");
            await CheckRightRailAnchor(shelf.Id, window, area, raisedRight, "after moving upward");
            await Task.Delay(200);
            CloseIsolated(ref shelf);

            shelf = await LaunchIsolated(profile.FullName, "--show");
            window = FindShelfWindow(shelf.Id);
            await WaitFor(() => IsWindowVisible(window), "Docked shelf visible after restart");
            Program.Check(NearRectangle(WindowRectangle(window), raisedRight), "Raised right dock position and size survive restart");
            var rail = FindOwnedWindow(shelf.Id, IsEdgeRailTitle);
            Program.Check(rail != 0 && !IsWindowVisible(rail) && Math.Abs(WindowRectangle(window).Right - area.Right) <= 2,
                "Right dock also shows one flush edge surface after restart");
            await CheckRightRailAnchor(shelf.Id, window, area, WindowRectangle(window), "after restarting");

            title = await TitlePoint(window);
            await WindowGesture(window, title, new Point(area.Left + 3, title.Y + 28));
            var dockedLeft = WindowRectangle(window);
            Program.Check(Math.Abs(dockedLeft.Left - area.Left) <= 2, "Releasing title at the left work-area edge snaps the shelf");
        }
        finally
        {
            CloseIsolated(ref shelf);
            profile.Delete(recursive: true);
        }
    }

    private static async Task CheckRightRailAnchor(int process, nint window, Rectangle area, Rectangle panel, string checkpoint)
    {
        nint rail = FindOwnedWindow(process, IsEdgeRailTitle);
        Program.Check(rail != 0 && !IsWindowVisible(rail), $"No separate rail while the shelf is open {checkpoint}");
        Move(new Point(area.Left + area.Width / 4, area.Top + 24));
        Program.Check(PostMessage(window, 0x8056, 0, 0), "Request isolated shelf hide");
        await WaitFor(() => !IsWindowVisible(window) && IsWindowVisible(rail), $"Dormant rail is visible {checkpoint}");
        var trigger = WindowRectangle(rail);
        Program.Check(Math.Abs(trigger.Top - panel.Top) <= 2 && Math.Abs(trigger.Right - panel.Right) <= 2,
            $"Dormant rail shares the upper-right edge {checkpoint} (panel {panel}, rail {trigger})");
        Program.Check(PostMessage(window, 0x8055, 0, 0), "Request isolated shelf reopen");
        await WaitFor(() => IsWindowVisible(window) && !IsWindowVisible(rail), $"Shelf reopens without a separate rail {checkpoint}");
        Program.Check(NearRectangle(WindowRectangle(window), panel), $"Reopened shelf retains placement {checkpoint}");
    }
    private async Task ExerciseEdgeDrop(nint fixture, Point source, Point destination)
    {
        var profile = Directory.CreateTempSubdirectory("dropshelf-edge-smoke-");
        Process? shelf = null;
        try
        {
            string state = Path.Combine(profile.FullName, "shelf.json");
            File.WriteAllText(state, """{"version":1,"settings":{"dockEdge":"Left"},"pinned":[]}""");
            string[] paths = [Path.Combine(profile.FullName, "a.txt"), Path.Combine(profile.FullName, "b.txt")];
            foreach (string path in paths) File.WriteAllText(path, "Windows OLE fixture");
            var fixtures = new (string Name, ShelfItem Item)[]
            {
                ("Unicode text", new ShelfItem { Text = Program.Text }),
                ("PNG pixels", new ShelfItem { Png = _png }),
                ("ordered file batch", new ShelfItem { Paths = paths })
            };
            Move(source);
            shelf = await LaunchIsolated(profile.FullName, "--watch");
            nint window = FindShelfWindow(shelf.Id);
            nint rail = FindOwnedWindow(shelf.Id, IsEdgeRailTitle);
            Program.Check(rail != 0 && !IsWindowVisible(window), "Only the dormant rail is shown before a drag");
            var railBounds = WindowRectangle(rail);
            int dormantWidth = railBounds.Width;
            var area = Screen.FromRectangle(railBounds).WorkingArea;
            Program.Check(Math.Abs(railBounds.Left - area.Left) <= 2, "Dormant rail sits flush to the work-area edge");
            Point railCenter = Center(railBounds);
            SetCursorPos(railCenter.X, railCenter.Y);
            await Task.Delay(350);
            Program.Check(CursorIsOver(rail) && IsWindowVisible(rail) && !IsWindowVisible(window),
                $"Dormant rail stays under the pointer without opening before the click (cursor {Cursor.Position}; rail {WindowRectangle(rail)}; rail HWND {rail:X}; hit {GetAncestor(WindowFromPoint(Cursor.Position), 2):X}; rail visible {IsWindowVisible(rail)}, panel visible {IsWindowVisible(window)})");
            SendMouse(2);
            await Task.Delay(25);
            ReleaseMouse();
            await WaitFor(() => IsWindowVisible(window) && !IsWindowVisible(rail), "A real left-click opens the dormant rail");
            Move(source);
            Program.Check(PostMessage(window, 0x8056, 0, 0), "Hide after the real edge click");
            await WaitFor(() => IsWindowVisible(rail) && !IsWindowVisible(window), "Dormant rail returns after the click test");
            nint temporary = 0;

            for (int index = 0; index < fixtures.Length; index++)
            {
                var fixtureItem = fixtures[index];
                _payload = fixtureItem.Item;
                SetForegroundWindow(fixture);
                await BeginDrag(source, 9, fixture);
                await WaitFor(() => IsWindowVisible(rail) && WindowRectangle(rail).Width > dormantWidth + 12,
                    $"Edge target is revealed for {fixtureItem.Name}");
                Program.Check(!IsWindowVisible(window), $"Edge target opens alone for {fixtureItem.Name}");

                Point target = Center(WindowRectangle(rail));
                Move(target);
                await Task.Delay(40);
                Program.Check(!IsWindowVisible(window), $"Quick drop still targets only the edge rail for {fixtureItem.Name}");
                ReleaseAt(rail, source);
                await WaitFor(() => !_effects.IsEmpty, $"Edge rail receives {fixtureItem.Name}");
                Program.Check(_effects.TryDequeue(out var result) && result == DragDropEffects.Copy,
                    $"Edge rail accepted {fixtureItem.Name} with native Copy effect");
                Move(source);
                await WaitFor(() => WindowRectangle(rail).Width <= dormantWidth, "Edge rail retracts after the drop");

                PostMessage(window, 0x8055, 0, 0);
                await WaitFor(() => IsWindowVisible(window), "Open shelf to inspect the directly staged item");
                await WaitFor(() => !IsWindowVisible(rail) && Math.Abs(WindowRectangle(window).Left - area.Left) <= 2,
                    "Flush dock is the only visible edge surface once open");
                temporary = ShelfList(window);
                await WaitFor(() => ListCount(temporary) == index + 1, "Direct drop produces exactly one temporary shelf entry");

                Point row = RowCenter(temporary, index);
                await BeginDrag(row, 23, window);
                await MoveAcross(new Point(row.X + 23, row.Y), destination);
                await Task.Delay(90);
                ReleaseAt(fixture, row);
                await WaitFor(() => !_received.IsEmpty, $"Retrieve {fixtureItem.Name} from the temporary shelf");
                Program.Check(_received.TryDequeue(out var outgoing) && Same(fixtureItem.Item, outgoing),
                    $"Retrieved {fixtureItem.Name} retained its native data");
                Program.Check(ReadPinned(state).Length == 0, "Quick edge drop did not persist the temporary item");

                Move(source);
                var closing = Stopwatch.StartNew();
                PostMessage(window, 0x8056, 0, 0);
                await WaitFor(() => IsWindowVisible(rail) && !IsWindowVisible(window), "Dormant rail returns after the full panel hides");
                var returnedRail = WindowRectangle(rail);
                Program.Check(Math.Abs(returnedRail.Left - area.Left) <= 2 && returnedRail.Width <= dormantWidth + 4,
                    $"Close restores only the attached dormant rail ({closing.Elapsed.TotalMilliseconds:F1} ms, startup {railBounds}, returned {returnedRail})");
            }

            const string stationaryPayload = "停留后原地放下 · stationary → rail 🧪";
            _payload = new ShelfItem { Text = stationaryPayload };
            SetForegroundWindow(fixture);
            await BeginDrag(source, 9, fixture);
            await WaitFor(() => RailExpanded(rail, dormantWidth), "Edge target opens for stationary dwell");
            Point stationaryTarget = Center(WindowRectangle(rail));
            Move(stationaryTarget);
            await WaitFor(() => IsWindowVisible(window), "Stationary dwell expands the full shelf");
            await Task.Delay(100);
            Program.Check(IsWindowVisible(rail) && CursorIsOver(rail) &&
                Math.Abs(Cursor.Position.X - stationaryTarget.X) <= 2 && Math.Abs(Cursor.Position.Y - stationaryTarget.Y) <= 2,
                "Active strip remains at the original native drop point above the expanded shelf");
            ReleaseAt(rail, source);
            await WaitFor(() => !_effects.IsEmpty, "Stationary drop completes after dwell");
            Program.Check(_effects.TryDequeue(out var stationaryEffect) && stationaryEffect == DragDropEffects.Copy,
                "Dropping without moving after expansion still returns native Copy");
            await WaitFor(() => ListCount(temporary) == fixtures.Length + 1,
                "Stationary drop adds one temporary item");
            SetForegroundWindow(window);
            Point stationaryRow = RowCenter(temporary, fixtures.Length);
            await BeginDrag(stationaryRow, 23, window);
            await MoveAcross(Cursor.Position, destination);
            await Task.Delay(90);
            ReleaseAt(fixture, stationaryRow);
            await WaitFor(() => !_received.IsEmpty, "Read back the stationary dwell drop");
            Program.Check(_received.TryDequeue(out var stationaryResult) && Same(_payload, stationaryResult),
                "Stationary dwell round trip retains exact native Unicode text");
            Move(source);
            Program.Check(PostMessage(window, 0x8056, 0, 0), "Hide after retrieving the stationary drop");
            await WaitFor(() => IsWindowVisible(rail) && !IsWindowVisible(window), "Return to the dormant strip after stationary drop");
            const string dwellPayload = "停留后拖入 · dwell → panel 🧪";
            _payload = new ShelfItem { Text = dwellPayload };
            SetForegroundWindow(fixture);
            await BeginDrag(source, 9, fixture);
            await WaitFor(() => IsWindowVisible(rail) && WindowRectangle(rail).Width > dormantWidth + 12,
                "Edge target opens for a native dwell-and-drop transfer");
            var opening = Stopwatch.StartNew();
            Move(Center(WindowRectangle(rail)));
            await WaitFor(() => IsWindowVisible(window), "Dwell makes the full shelf visible");
            var firstVisible = opening.Elapsed.TotalMilliseconds;
            var visibleDropTarget = await PinDropPoint(window);
            Move(visibleDropTarget);
            await WaitFor(() => !IsWindowVisible(rail) && Math.Abs(WindowRectangle(window).Left - area.Left) <= 2,
                "Moving inward hands the gesture off to the flush panel");
            Console.WriteLine($"Dwell: first visible {firstVisible:F1} ms; panel handoff {opening.Elapsed.TotalMilliseconds:F1} ms. Includes dwell and polling.");
            await Task.Delay(50);
            ReleaseAt(window, source);
            await WaitFor(() => !_effects.IsEmpty, "Original drag transfers directly into the full panel after dwell");
            Program.Check(_effects.TryDequeue(out var dwellEffect) && dwellEffect == DragDropEffects.Copy &&
                ReadPinned(state).SingleOrDefault()?.Text == dwellPayload, "Dwell preserves the same original Unicode gesture and payload");
            Move(source);
            await WaitFor(() => IsWindowVisible(rail) && !IsWindowVisible(window), "Returning to the source retracts to the dormant rail");

            _payload = new ShelfItem { Text = "cancel after dwell" };
            SetForegroundWindow(fixture);
            await BeginDrag(source, 9, fixture);
            await WaitFor(() => IsWindowVisible(rail) && WindowRectangle(rail).Width > dormantWidth + 12, "Edge target reopens for dwell");
            Move(Center(WindowRectangle(rail)));
            await WaitFor(() => IsWindowVisible(window) && IsWindowVisible(rail), "Dwell opens the shelf while keeping the active rail");
            Move(source);
            SetForegroundWindow(fixture);
            keybd_event(0x1B, 0, 0, 0);
            await Task.Delay(35);
            keybd_event(0x1B, 0, 2, 0);
            await WaitFor(() => !_effects.IsEmpty, "Escape cancels the dwell drag");
            ReleaseMouse();
            Program.Check(_effects.TryDequeue(out var canceled) && canceled == DragDropEffects.None &&
                ListCount(temporary) == fixtures.Length + 2 && ReadPinned(state).SingleOrDefault()?.Text == dwellPayload,
                "Dwell expands the shelf and Escape does not stage the payload");
            await WaitFor(() => IsWindowVisible(rail) && !IsWindowVisible(window), "Escape eventually restores only the dormant rail");

        }
        finally
        {
            CloseIsolated(ref shelf);
            profile.Delete(recursive: true);
        }
    }


    private async Task ExerciseItems(Point retreat)
    {
        var profile = Directory.CreateTempSubdirectory("setledge-items-smoke-");
        Process? shelf = null;
        try
        {
            var state = Path.Combine(profile.FullName, "shelf.json");
            File.WriteAllText(state, System.Text.Json.JsonSerializer.Serialize(new
            {
                version = 1, settings = new { dockEdge = "Left" },
                pinned = new[] { new { text = Program.Text, pinned = true } }
            }));
            shelf = await LaunchIsolated(profile.FullName, "--show");
            nint window = FindShelfWindow(shelf.Id);
            await WaitFor(() => IsWindowVisible(window), "Shelf opens for row interactions");
            await FindPinButton(window);
            await Task.Delay(150);
            var textRow = RowCenter(ShelfList(window), 0);
            await CheckRowEditor(window, shelf.Id, textRow);

            SetCursorPos(retreat.X, retreat.Y);
            await Task.Delay(50);
            SetCursorPos(textRow.X, textRow.Y);
            await Task.Delay(60);
            Program.Check(CursorIsOver(window), "Hover pointer remains over the pinned row");
            await WaitFor(() => FindPreviewTooltip(shelf.Id) != 0, "Hover over the Unicode row shows its preview tooltip");
            Program.Check(CursorIsOver(window), "Hover preview appears without stealing the row pointer");
        }
        finally
        {
            CloseIsolated(ref shelf);
            profile.Delete(recursive: true);
        }
    }

    private static nint FindPreviewTooltip(int process)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != process || !IsWindowVisible(window)) return true;
            var name = new System.Text.StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (!name.ToString().Contains("tooltips_class32", StringComparison.OrdinalIgnoreCase)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    private async Task<Process> LaunchIsolated(string profile, params string[] options)
    {
        string marker = Path.Combine(profile, "ready.txt");
        File.Delete(marker);
        var start = new ProcessStartInfo(_exe) { UseShellExecute = false };
        foreach (var argument in new[] { "--data-dir", profile, "--benchmark-ready", marker }.Concat(options))
            start.ArgumentList.Add(argument);
        Process? process = Process.Start(start) ?? throw new InvalidOperationException("Candidate launch failed.");
        try
        {
            await WaitFor(() => File.Exists(marker) && FindShelfWindow(process.Id) != 0, "Placement candidate readiness");
            return process;
        }
        catch
        {
            CloseIsolated(ref process);
            throw;
        }
    }

    private static void CloseIsolated(ref Process? process)
    {
        if (process is null) return;
        using (process)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        }
        process = null;
    }

    private static async Task<Point> TitlePoint(nint window)
    {
        nint title = 0;
        await WaitFor(() =>
        {
            EnumChildWindows(window, (child, _) =>
            {
                var value = new StringBuilder(64);
                SendMessageTimeout(child, 0x000D, value.Capacity, value, 2, 200, out _);
                if (!IsShelfTitle(value.ToString())) return true;
                title = child;
                return false;
            }, 0);
            return title != 0;
        }, "Find the draggable shelf heading");
        return Center(WindowRectangle(title));
    }

    private static async Task WindowGesture(nint window, Point from, Point to)
    {
        Move(from);
        await Task.Delay(65);
        if (!CursorIsOver(window))
            throw new InvalidOperationException($"The candidate does not own the grip at {from} (bounds {WindowRectangle(window)}; cursor {Cursor.Position}).");
        SendMouse(2);
        try
        {
            await Task.Delay(30);
            await MoveAcross(from, to);
        }
        finally { ReleaseMouse(); }
        await Task.Delay(150);
    }

    private static async Task CheckRowEditor(nint window, int process, Point textRow)
    {
        SetCursorPos(textRow.X, textRow.Y);
        await Task.Delay(35);
        Program.Check(CursorIsOver(window), "Row is the actual pointer target before right-click");
        SendMouse(8); // Right mouse button down.
        await Task.Delay(25);
        SendMouse(16); // Right mouse button up.
        nint editor = 0;
        await WaitFor(() => (editor = FindOwnedWindow(process, title => title == "Edit shelf item")) != 0 &&
            IsWindowVisible(editor), "Right-click opens the Unicode row editor");
        Program.Check(PostMessage(editor, 0x0010, 0, 0), "The real row right-click opens the editor and can cancel without changes");
        await WaitFor(() => !IsWindowVisible(editor), "Closing the editor cancels changes");
    }

    private static async Task ExerciseResize(nint window, string name, int x, int y, bool grow)
    {
        var original = WindowRectangle(window);
        var origin = new Point(GripCoordinate(original.Left, original.Right, x), GripCoordinate(original.Top, original.Bottom, y));
        int amount = grow ? 32 : -24;
        await WindowGesture(window, origin, new Point(origin.X + x * amount, origin.Y + y * amount));
        var actual = WindowRectangle(window);
        bool width = x switch
        {
            0 => Math.Abs(actual.Width - original.Width) <= 4,
            -1 => Math.Abs(actual.Right - original.Right) <= 5 && Math.Abs((actual.Width - original.Width) - amount) <= 7,
            _ => Math.Abs(actual.Left - original.Left) <= 5 && Math.Abs((actual.Width - original.Width) - amount) <= 7
        };
        bool height = y switch
        {
            0 => Math.Abs(actual.Height - original.Height) <= 4,
            -1 => Math.Abs(actual.Bottom - original.Bottom) <= 5 && Math.Abs((actual.Height - original.Height) - amount) <= 7,
            _ => Math.Abs(actual.Top - original.Top) <= 5 && Math.Abs((actual.Height - original.Height) - amount) <= 7
        };
        Program.Check(width && height, $"Real {name} resize grip ({original} → {actual})");
    }

    private static int GripCoordinate(int low, int high, int side) => side switch
    {
        -1 => low + 3,
        1 => high - 3,
        _ => (low + high) / 2
    };

    private static bool NearRectangle(Rectangle actual, Rectangle expected) =>
        Math.Abs(actual.X - expected.X) <= 6 && Math.Abs(actual.Y - expected.Y) <= 6 &&
        Math.Abs(actual.Width - expected.Width) <= 6 && Math.Abs(actual.Height - expected.Height) <= 6;

    private static int ListCount(nint list)
    {
        SendMessageTimeout(list, 0x1004, 0, 0, 2, 200, out var result); // LVM_GETITEMCOUNT
        return result.ToInt32();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
}
