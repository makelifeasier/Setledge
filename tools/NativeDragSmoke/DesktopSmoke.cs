using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Setledge;

internal sealed partial class DesktopSmoke : ApplicationContext
{
    private const int WaitMilliseconds = 8000;
    private readonly Form _fixtureWindow = new();
    private readonly Label _source = new() { Text = "Drag fixture", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Top, Height = 78 };
    private readonly Label _destination = new() { Text = "Drop verification", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, AllowDrop = true };
    private readonly ConcurrentQueue<ShelfItem> _received = new();
    private readonly ConcurrentQueue<DragDropEffects> _effects = new();
    private readonly string _exe;
    private readonly byte[] _png;
    private readonly string? _chrome;
    private readonly bool _motion;
    private readonly bool _placement;
    private readonly bool _edge;
    private readonly bool _items;
    private readonly bool _floating;
    private readonly bool _collectionsMode;
    private long _nativeStart;
    private ShelfItem? _payload;
    private Point? _pressed;
    private int _startedDrags;

    internal Exception? Failure { get; private set; }

    internal DesktopSmoke(string exe, byte[] png, string? chrome, bool motion, bool placement, bool edge, bool floating, bool collections, bool items)
    {
        _exe = exe;
        _png = png;
        _chrome = chrome;
        _motion = motion;
        _placement = placement;
        _edge = edge;
        _items = items;
        _floating = floating;
        _collectionsMode = collections;
        var area = Screen.PrimaryScreen!.WorkingArea;
        _fixtureWindow.Text = "DropShelf test fixtures";
        _fixtureWindow.StartPosition = FormStartPosition.Manual;
        var fixtureX = area.Left + (area.Width - 260) / 2;
        var fixtureY = collections ? area.Bottom - 225 : area.Top + (area.Height - 200) / 2;
        _fixtureWindow.TopMost = collections || edge || motion;
        _fixtureWindow.Bounds = new Rectangle(fixtureX, fixtureY, 260, 200);
        _fixtureWindow.Controls.Add(_destination);
        _fixtureWindow.Controls.Add(_source);
        _source.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _pressed = e.Location;
        };
        _source.MouseUp += (_, _) => _pressed = null;
        _source.MouseMove += (_, e) =>
        {
            if (_pressed is not { } start || e.Button != MouseButtons.Left || Math.Abs(start.X - e.X) < 4)
                return;
            _pressed = null;
            Interlocked.Increment(ref _startedDrags);
            var data = OleTransfer.Write([_payload ?? throw new InvalidOperationException("No staged fixture.")])
                ?? throw new InvalidOperationException("Could not write the staged fixture.");
            Volatile.Write(ref _nativeStart, Stopwatch.GetTimestamp());
            _effects.Enqueue(_source.DoDragDrop(data, DragDropEffects.Copy));
        };
        _destination.DragEnter += (_, e) => e.Effect = OleTransfer.CanRead(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        _destination.DragDrop += (_, e) =>
        {
            if (OleTransfer.Read(e.Data) is { } item)
            {
                _received.Enqueue(item);
                e.Effect = DragDropEffects.Copy;
            }
        };

        MainForm = _fixtureWindow;
        _fixtureWindow.Shown += RunDesktopChecks;
        _fixtureWindow.Show();
    }

    private async void RunDesktopChecks(object? sender, EventArgs e)
    {
        Point source = Center(_source.RectangleToScreen(_source.ClientRectangle));
        Point destination = Center(_destination.RectangleToScreen(_destination.ClientRectangle));
        Point originalCursor = Cursor.Position;
        try
        {
            nint fixtureWindow = _fixtureWindow.Handle;
            await Task.Run(async () =>
            {
                if (_placement) await ExercisePlacement();
                else if (_edge) await ExerciseEdgeDrop(fixtureWindow, source, destination);
                else if (_items) await ExerciseItems(source);
                else if (_floating) await ExerciseFloating(fixtureWindow, source, destination);
                else if (_collectionsMode) await ExerciseCollections(fixtureWindow, source, destination);
                else await Exercise(fixtureWindow, source, destination);
            });
        }
        catch (Exception error)
        {
            Failure = error;
        }
        finally
        {
            ReleaseMouse();
            SetCursorPos(originalCursor.X, originalCursor.Y);
            _fixtureWindow.Close();
        }
    }

    private async Task Exercise(nint fixtureWindow, Point source, Point destination)
    {
        var directory = Directory.CreateTempSubdirectory("dropshelf-drag-smoke-");
        Process? shelf = null;
        try
        {
            string stateFile = Path.Combine(directory.FullName, "shelf.json");
            string marker = Path.Combine(directory.FullName, "ready.txt");
            File.WriteAllText(stateFile, """{"version":1,"settings":{"dockEdge":"Left"},"pinned":[]}""");
            string[] paths = [Path.Combine(directory.FullName, "first.txt"), Path.Combine(directory.FullName, "second.txt")];
            File.WriteAllText(paths[0], "first fixture");
            File.WriteAllText(paths[1], "second fixture");
            var start = new ProcessStartInfo(_exe) { UseShellExecute = false };
            foreach (var argument in new[] { "--data-dir", directory.FullName, "--watch", "--benchmark-ready", marker })
                start.ArgumentList.Add(argument);
            shelf = Process.Start(start) ?? throw new InvalidOperationException("Candidate launch failed.");
            await WaitFor(() => File.Exists(marker), "Candidate readiness");
            nint window = FindShelfWindow(shelf.Id);
            if (window == 0)
                throw new InvalidOperationException("Shelf window not found in the isolated process.");
            nint rail = FindOwnedWindow(shelf.Id, IsEdgeRailTitle);
            var dormantWidth = rail != 0 ? WindowRectangle(rail).Width : 0;

            _payload = new ShelfItem { Text = Program.Text };
            var openCapture = _motion ? ObserveOpening(window) : null;
            await BeginDrag(source, 9, fixtureWindow);
            await WaitFor(() => Volatile.Read(ref _startedDrags) > 0, "Fixture source begins a native OLE drag");
            await RevealFromDrag(window, rail, dormantWidth);
            var openFrames = openCapture is null ? null : await openCapture;
            var heading = await FindShortcutsHeading(window);
            Point center = Center(WindowRectangle(heading));
            await MoveAcross(Cursor.Position, center);
            await Task.Delay(180);
            if (_motion && openFrames is not null)
                Console.WriteLine($"Opening diagnostic: foreground={GetForegroundWindow():X}; source={fixtureWindow:X}; shelf={window:X}; cursor={Cursor.Position}; {FormatFrames(openFrames)}");
            SetForegroundWindow(fixtureWindow);
            keybd_event(0x1B, 0, 0, 0);
            await Task.Delay(35);
            keybd_event(0x1B, 0, 2, 0);
            await WaitFor(() => !_effects.IsEmpty, "Escape returns control to the drag source");
            var closeCapture = _motion ? ObserveClosing(window) : null;
            Move(source);
            SetForegroundWindow(fixtureWindow);
            try
            {
                await WaitFor(() => !IsWindowVisible(window), "Escape clears the watcher while the mouse remains pressed");
            }
            catch (TimeoutException)
            {
                Console.WriteLine($"Escape diagnostic: foreground={GetForegroundWindow():X}, fixture={fixtureWindow:X}, shelf={window:X}, cursor={Cursor.Position}, shelf bounds={WindowRectangle(window)}");
                throw;
            }
            if (closeCapture is not null && openFrames is not null)
                CheckMotion(openFrames, await closeCapture);
            ReleaseMouse();
            Program.Check(_effects.TryDequeue(out var canceled) && canceled == DragDropEffects.None && ReadPinned(stateFile).Length == 0,
                "Escaped native drag leaves shelf empty");

            ShelfItem[] fixtures = [new() { Text = Program.Text }, new() { Png = _png }, new() { Paths = paths }];
            for (int index = 0; index < fixtures.Length; index++)
            {
                var fixture = fixtures[index];
                string name = fixture.Paths.Length > 0 ? "Grouped Windows files" : fixture.Png is not null ? "PNG image" : "Unicode text";
                _payload = fixture;
                byte? releaseOpacity = null;
                if (_motion && index == 0)
                {
                    releaseOpacity = await DropAtFirstReveal(source, fixtureWindow, window, heading, rail, dormantWidth);
                }
                else
                {
                    await BeginDrag(source, 9, fixtureWindow);
                    await RevealFromDrag(window, rail, dormantWidth);
                    center = await ShortcutsDropPoint(window);
                    await MoveAcross(Cursor.Position, center);
                    await Task.Delay(100);
                    ReleaseAt(window, source);
                }
                await WaitFor(() => !_effects.IsEmpty, $"{name} incoming OLE result");
                Program.Check(_effects.TryDequeue(out var result) && result == DragDropEffects.Copy, $"{name} incoming native OLE effect");
                if (releaseOpacity is < byte.MaxValue)
                    Console.WriteLine("PASS Native text was accepted before the shelf reached full opacity");
                var items = ReadPinned(stateFile);
                Program.Check(items.Length == index + 1 && Same(fixture, items[index]), $"{name} persisted payload");

                PostMessage(window, 0x8055, 0, 0);
                await Task.Delay(170);
                Point row = RowCenter(ShortcutsList(window), index);
                await BeginDrag(row, -24, window);
                await MoveAcross(new Point(row.X - 24, row.Y), destination);
                await Task.Delay(180);
                ReleaseAt(fixtureWindow, row);
                await WaitFor(() => !_received.IsEmpty, $"{name} outgoing OLE callback");
                Program.Check(_received.TryDequeue(out var outgoing) && Same(fixture, outgoing), $"{name} outgoing native OLE payload");
            }

            if (_chrome is not null)
                await ExerciseChrome(_chrome, directory.FullName, window, stateFile);
        }
        finally
        {
            if (shelf is not null)
            {
                using (shelf)
                {
                    if (!shelf.HasExited)
                    {
                        shelf.Kill();
                        shelf.WaitForExit(3000);
                    }
                }
            }
            directory.Delete(recursive: true);
        }
    }

    private async Task ExerciseChrome(string chromeExe, string directory, nint shelf, string stateFile)
    {
        string html = Path.Combine(directory, "browser-image.html");
        string pixels = Convert.ToBase64String(_png);
        File.WriteAllText(html,
            $"<!doctype html><title>DropShelf Browser Fixture</title><style>html,body{{margin:0;overflow:hidden}}img{{display:block;width:100vw;height:100vh}}</style><img alt='Fixture' src='data:image/png;base64,{pixels}'>");

        var desktop = Screen.PrimaryScreen!.WorkingArea;
        var start = new ProcessStartInfo(chromeExe) { UseShellExecute = false };
        foreach (string argument in new[]
        {
            "--user-data-dir=" + Path.Combine(directory, "chrome-profile"),
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-sync",
            "--disable-background-networking",
            "--disable-extensions",
            "--window-size=400,400",
            $"--window-position={desktop.Left + desktop.Width / 2},{desktop.Top + 12}",
            "--app=" + new Uri(html).AbsoluteUri
        })
            start.ArgumentList.Add(argument);

        using var chrome = Process.Start(start) ?? throw new InvalidOperationException("Chrome fixture launch failed.");
        try
        {
            nint browser = 0;
            await WaitFor(() => (browser = FindOwnedWindow(chrome.Id, title => title.Contains("DropShelf Browser Fixture"))) != 0,
                "Chrome fixture window");
            await Task.Delay(300);
            PostMessage(shelf, 0x8055, 0, 0);
            await WaitFor(() => IsWindowVisible(shelf), "Reopen shelf for local browser fixture");
            Point target = await ShortcutsDropPoint(shelf);
            Point origin = Center(WindowRectangle(browser));
            SetForegroundWindow(browser);
            int count = ReadPinned(stateFile).Length;

            await BeginDrag(origin, -27, browser);
            await MoveAcross(new Point(origin.X - 27, origin.Y), target);
            await Task.Delay(240);
            ReleaseAt(shelf, origin);

            await WaitFor(() => ReadPinned(stateFile).Length > count, "Chrome local image drops through native Windows OLE");
            Program.Check(Program.IsFixtureImage(ReadPinned(stateFile)[count].Png), "Shelf receives original Chrome image pixels");
        }
        finally
        {
            if (!chrome.HasExited)
            {
                chrome.Kill(entireProcessTree: true);
                chrome.WaitForExit(3000);
            }
        }
    }

    private static async Task RevealFromDrag(nint shelf, nint rail, int dormantWidth)
    {
        await WaitFor(() => IsWindowVisible(shelf) || RailExpanded(rail, dormantWidth),
            "Global watcher detects native OLE by revealing the shelf or active edge");
        if (!IsWindowVisible(shelf))
        {
            Move(Center(WindowRectangle(rail)));
            await WaitFor(() => IsWindowVisible(shelf), "Native OLE hover expands the full shelf");
        }
    }

    private static bool RailExpanded(nint rail, int width) =>
        rail != 0 && IsWindowVisible(rail) && WindowRectangle(rail).Width > width + 10;

    private async Task<byte> DropAtFirstReveal(Point origin, nint fixture, nint shelf, nint heading, nint rail, int dormantWidth)
    {
        Move(origin);
        await Task.Delay(100);
        if (!CursorIsOver(fixture))
            throw new InvalidOperationException("The fixture drag source is obscured by another window.");
        SendMouse(2);
        await Task.Delay(90);
        for (int step = 1; step <= 6 && !IsWindowVisible(shelf) && !RailExpanded(rail, dormantWidth); step++)
        {
            Move(new Point(origin.X + 9 * step / 6, origin.Y));
            await Task.Delay(14);
        }

        var watch = Stopwatch.StartNew();
        bool approached = false;
        while (!IsWindowVisible(shelf))
        {
            if (watch.ElapsedMilliseconds >= WaitMilliseconds)
                throw new TimeoutException("Shelf did not open for the early drop.");
            if (!approached && RailExpanded(rail, dormantWidth))
            {
                Move(Center(WindowRectangle(rail)));
                approached = true;
            }
            await Task.Delay(3);
        }
        byte firstOpacity = WindowOpacity(shelf);
        Move(Center(WindowRectangle(heading)));
        await Task.Delay(12);
        byte releaseOpacity = WindowOpacity(shelf);
        ReleaseAt(shelf, origin);
        Console.WriteLine($"Early native drop: first opacity={firstOpacity}; release opacity={releaseOpacity}; {Stopwatch.GetElapsedTime(Volatile.Read(ref _nativeStart)).TotalMilliseconds:F1} ms from fixture DoDragDrop to release.");
        return releaseOpacity;
    }

    private Task<List<MotionFrame>> ObserveOpening(nint shelf) => Task.Run(() =>
    {
        var timeout = Stopwatch.StartNew();
        while (!IsWindowVisible(shelf))
        {
            if (timeout.ElapsedMilliseconds >= WaitMilliseconds)
                throw new TimeoutException("No opening samples for the native OLE gesture.");
            Thread.Sleep(2);
        }

        var start = Volatile.Read(ref _nativeStart);
        var frames = new List<MotionFrame>();
        var capture = Stopwatch.StartNew();
        do
        {
            RecordFrame(frames, shelf, start);
            Thread.Sleep(2);
        } while (capture.ElapsedMilliseconds < 230);
        return frames;
    });

    private static Task<List<MotionFrame>> ObserveClosing(nint shelf) => Task.Run(() =>
    {
        var frames = new List<MotionFrame>();
        var start = Stopwatch.GetTimestamp();
        while (IsWindowVisible(shelf))
        {
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= WaitMilliseconds)
                throw new TimeoutException("No end to the auto-hide motion.");
            RecordFrame(frames, shelf, start);
            Thread.Sleep(2);
        }
        return frames;
    });

    private static void RecordFrame(List<MotionFrame> frames, nint shelf, long timestamp)
    {
        var bounds = WindowRectangle(shelf);
        byte opacity = WindowOpacity(shelf);
        if (!IsWindowVisible(shelf)) return;
        if (frames.Count == 0 || frames[^1].Bounds != bounds || frames[^1].Opacity != opacity)
            frames.Add(new MotionFrame(bounds, opacity, Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds));
    }

    private static byte WindowOpacity(nint window) =>
        GetLayeredWindowAttributes(window, out _, out byte opacity, out uint flags) && (flags & 2) != 0
            ? opacity
            : byte.MaxValue;

    private static void CheckMotion(List<MotionFrame> opening, List<MotionFrame> closing)
    {
        var target = opening[^1].Bounds;
        Program.Check(opening.Concat(closing).All(frame => frame.Bounds == target),
            "Reveal and auto-hide keep the original native drop target at a fixed location and size");
        bool animations = (!SystemParametersInfo(0x1042, 0, out bool clientEnabled, 0) || clientEnabled) &&
            (!SystemParametersInfo(0x1002, 0, out bool menuEnabled, 0) || menuEnabled);
        Console.WriteLine($"Windows animation effects enabled: {animations}");
        Console.WriteLine($"Reveal attributes, elapsed since fixture DoDragDrop: {FormatFrames(opening)}");
        Console.WriteLine($"Auto-hide attributes, elapsed since leaving the shelf: {FormatFrames(closing)}");
        if (!animations)
        {
            Program.Check(opening.All(frame => frame.Opacity == byte.MaxValue) && closing.All(frame => frame.Opacity == byte.MaxValue),
                "Reduced motion holds full opacity");
            return;
        }
        Program.Check(opening.Count >= 2 && opening.Zip(opening.Skip(1)).All(pair => pair.First.Opacity < pair.Second.Opacity)
                && opening[^1].Opacity == byte.MaxValue,
            "Reveal increases opacity to the fully visible shelf without moving the drop target");
        Program.Check(closing.Count >= 2 && closing.Zip(closing.Skip(1)).All(pair => pair.First.Opacity > pair.Second.Opacity),
            "Auto-hide decreases opacity without moving the drop target");
    }

    private static string FormatFrames(IEnumerable<MotionFrame> frames) =>
        string.Join(", ", frames.Select(frame => $"{frame.TimeMs:F1}ms:alpha={frame.Opacity},X={frame.Bounds.X}"));

    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(nint window, out uint colorKey, out byte opacity, out uint flags);

    private readonly record struct MotionFrame(Rectangle Bounds, byte Opacity, double TimeMs);
    private static bool Same(ShelfItem expected, ShelfItem actual) =>
        expected.Text == actual.Text && expected.Paths.SequenceEqual(actual.Paths)
        && (expected.Png is null ? actual.Png is null : Program.IsFixtureImage(actual.Png));

    private static ShelfItem[] ReadPinned(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("pinned").Deserialize<ShelfItem[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static async Task WaitFor(Func<bool> ready, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.ElapsedMilliseconds >= WaitMilliseconds)
                throw new TimeoutException(description);
            await Task.Delay(30);
        }
    }

    private static async Task BeginDrag(Point origin, int offset, nint sourceWindow)
    {
        Move(origin);
        await Task.Delay(100);
        if (!CursorIsOver(sourceWindow))
            throw new InvalidOperationException("The fixture drag source is obscured by another window.");

        SendMouse(2);
        await Task.Delay(90);
        for (int step = 1; step <= 6; step++)
        {
            Move(new Point(origin.X + offset * step / 6, origin.Y));
            await Task.Delay(25);
        }
    }

    private static async Task MoveAcross(Point origin, Point destination)
    {
        for (int step = 1; step <= 8; step++)
        {
            Move(new Point(origin.X + (destination.X - origin.X) * step / 8, origin.Y + (destination.Y - origin.Y) * step / 8));
            await Task.Delay(35);
        }
    }

    private static void Move(Point point)
    {
        var desktop = SystemInformation.VirtualScreen;
        int x = (int)(((long)point.X - desktop.Left) * 65535 / Math.Max(1, desktop.Width - 1));
        int y = (int)(((long)point.Y - desktop.Top) * 65535 / Math.Max(1, desktop.Height - 1));
        SendMouse(0xC001, x, y); // MOVE | ABSOLUTE | VIRTUALDESK
    }

    private static void ReleaseAt(nint target, Point retreat)
    {
        if (!CursorIsOver(target))
        {
            Move(retreat);
            ReleaseMouse();
            throw new InvalidOperationException("The fixture drop target is obscured by another window.");
        }

        ReleaseMouse();
    }

    private static bool CursorIsOver(nint window) => GetAncestor(WindowFromPoint(Cursor.Position), 2) == window;

    private static void ReleaseMouse() => SendMouse(4);

    private static void SendMouse(uint flags, int x = 0, int y = 0)
    {
        MouseInput[] input = [new() { X = x, Y = y, Flags = flags }];
        if (SendInput(1, input, Marshal.SizeOf<MouseInput>()) != 1)
            throw new InvalidOperationException("The interactive desktop does not accept mouse input.");
    }

    private static Point Center(Rectangle rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);

    private static Rectangle WindowRectangle(nint window)
    {
        if (!GetWindowRect(window, out var rect))
            throw new InvalidOperationException("Could not read shelf bounds.");
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    private static nint FindShelfWindow(int process) => FindOwnedWindow(process, IsShelfTitle);

    private static bool IsShelfTitle(string title) => title is "Setledge" or "DropShelf";
    private static bool IsEdgeRailTitle(string title) => title is "Setledge trigger" or "DropShelf trigger";
    private static bool IsCollectionsTitle(string title) => title is "Setledge Collections" or "DropShelf Collections";

    private static nint FindOwnedWindow(int process, Func<string, bool> matchesTitle)
    {
        nint found = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner != process)
                return true;

            var title = new StringBuilder(64);
            GetWindowText(window, title, title.Capacity);
            if (!matchesTitle(title.ToString()))
                return true;

            found = window;
            return false;
        }, 0);
        return found;
    }

    private static async Task<Point> ShortcutsDropPoint(nint shelf) =>
        Center(WindowRectangle(await FindShortcutsHeading(shelf)));

    private static async Task<nint> FindShortcutsHeading(nint shelf)
    {
        nint heading = 0;
        await WaitFor(() =>
        {
            EnumChildWindows(shelf, (window, _) =>
            {
                var text = new StringBuilder(128);
                SendMessageTimeout(window, 0x000D, text.Capacity, text, 2, 200, out _);
                if (text.ToString().StartsWith("Shortcuts", StringComparison.Ordinal))
                {
                    heading = window;
                    return false;
                }
                return true;
            }, 0);
            return heading != 0;
        }, "Shortcuts drop heading");
        return heading;
    }

    private static nint ShortcutsList(nint shelf) => ShelfLists(shelf).First();

    private static nint[] ShelfLists(nint shelf)
    {
        var lists = new List<nint>();
        EnumChildWindows(shelf, (window, _) =>
        {
            var className = new StringBuilder(128);
            GetClassName(window, className, className.Capacity);
            if (className.ToString().Contains("SysListView32", StringComparison.OrdinalIgnoreCase))
                lists.Add(window);
            return true;
        }, 0);
        if (lists.Count < 2) throw new InvalidOperationException("Shelf lists have no native windows.");
        return lists.OrderBy(window => WindowRectangle(window).Top).ToArray();
    }

    private static Point RowCenter(nint list, int index)
    {
        var iid = typeof(Accessibility.IAccessible).GUID;
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(list, 0xFFFFFFFC, ref iid, out var accessible));
        try
        {
            ((Accessibility.IAccessible)accessible).accLocation(out int x, out int y, out int width, out int height, index + 1);
            if (width < 2 || height < 2)
                throw new InvalidOperationException($"The shelf row {index} was not visible.");
            return new Point(x + Math.Min(90, width / 2), y + height / 2);
        }
        finally
        {
            Marshal.ReleaseComObject(accessible);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool Enumerator(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public uint Kind;
        public MouseData Data;
        public int X { set => Data.X = value; }
        public int Y { set => Data.Y = value; }
        public uint Flags { set => Data.Flags = value; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X, Y;
        public uint Wheel, Flags, Time;
        public nint ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] MouseInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(Enumerator next, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, Enumerator next, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder className, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool enabled, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, int message, nint wParam, StringBuilder text, uint flags, uint timeout, out nint result);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object accessible);
}
