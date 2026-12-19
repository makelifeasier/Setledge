using System.Runtime.InteropServices;

namespace Setledge;

internal sealed partial class ShelfSettings
{
    public bool Floating { get; set; }
    public string? FloatingMonitor { get; set; }
    public string? DockMonitor { get; set; }
    public Dictionary<string, WindowGeometry> FloatingWindows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, WindowGeometry> DockedWindows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record WindowGeometry(int X, int Y, int Width, int Height);

internal static class ShelfPlacement
{
    internal static Screen FindScreen(string? name, Screen fallback) =>
        Screen.AllScreens.FirstOrDefault(screen => string.Equals(screen.DeviceName, name, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    internal static Rectangle Resolve(ShelfSettings settings, string monitor, Rectangle area, int dpi, Size preferred)
    {
        // When the saved display is missing, project its relative position onto the fallback
        // work area without writing over either display's saved geometry.
        var placements = settings.Floating ? settings.FloatingWindows : settings.DockedWindows;
        var savedMonitor = settings.Floating ? settings.FloatingMonitor : settings.DockMonitor;
        if (!placements.TryGetValue(monitor, out var saved) && savedMonitor is not null)
            placements.TryGetValue(savedMonitor, out saved);

        var restored = saved is null ? new Rectangle(area.Location, preferred) : Restore(saved, area, dpi);
        int marginX = Math.Min(8, Math.Max(0, (area.Width - 1) / 2));
        int marginY = Math.Min(8, Math.Max(0, (area.Height - 1) / 2));
        int width = Math.Min(restored.Width, area.Width - marginX * 2);
        int height = Math.Min(restored.Height, area.Height - marginY * 2);
        if (settings.Floating)
            return saved is not null ? restored : new Rectangle(area.Left + (area.Width - width) / 2,
                area.Top + (area.Height - height) / 2, width, height);

        int x = settings.DockEdge == "Left" ? area.Left : area.Right - width;
        int offset = settings.EdgeOffset < 0 ? (area.Height - height) / 2 : settings.EdgeOffset;
        int y = saved is null ? area.Top + Math.Clamp(offset, marginY, area.Height - height - marginY)
            : Math.Clamp(restored.Top, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    internal static Rectangle KeepVisible(Rectangle bounds, Rectangle area)
    {
        var width = Math.Clamp(bounds.Width, 1, area.Width);
        var height = Math.Clamp(bounds.Height, 1, area.Height);
        return new Rectangle(
            Math.Clamp(bounds.X, area.Left, area.Right - width),
            Math.Clamp(bounds.Y, area.Top, area.Bottom - height), width, height);
    }

    internal static WindowGeometry Remember(Rectangle bounds, Rectangle area, int dpi) =>
        new(Dip(bounds.X - area.Left, dpi), Dip(bounds.Y - area.Top, dpi),
            Dip(bounds.Width, dpi), Dip(bounds.Height, dpi));

    internal static Rectangle Restore(WindowGeometry geometry, Rectangle area, int dpi) => KeepVisible(
        new Rectangle(area.Left + Pixels(Math.Clamp(geometry.X, -100000, 100000), dpi),
            area.Top + Pixels(Math.Clamp(geometry.Y, -100000, 100000), dpi),
            Pixels(Math.Clamp(geometry.Width, 320, 100000), dpi),
            Pixels(Math.Clamp(geometry.Height, 390, 100000), dpi)), area);

    internal static Rectangle RailBounds(Rectangle area, int shelfTop, int width, int height, bool left)
    {
        var y = Math.Clamp(shelfTop, area.Top, area.Bottom - 1);
        return new Rectangle(left ? area.Left : area.Right - width, y, width, Math.Min(height, area.Bottom - y));
    }
    internal static string? SnapEdge(Rectangle bounds, Rectangle area, int dpi)
    {
        var distanceToLeft = Math.Abs(bounds.Left - area.Left);
        var distanceToRight = Math.Abs(bounds.Right - area.Right);
        return Math.Min(distanceToLeft, distanceToRight) <= Pixels(24, dpi)
            ? distanceToLeft <= distanceToRight ? "Left" : "Right"
            : null;
    }

    private static int Dip(int value, int dpi) => (int)Math.Round(value * 96d / dpi);
    internal static int Pixels(int value, int dpi) => (int)Math.Round(value * dpi / 96d);

    internal static int Dpi(Screen screen)
    {
        var bounds = screen.Bounds;
        var monitor = MonitorFromPoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), 2);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? (int)dpi : 96;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
}

internal sealed partial class ShelfWindow
{
    private const int NcCalculate = 0x0083;
    private const int NcHitTest = 0x0084;
    private const int NcLeftButtonDown = 0x00A1;
    private const int ActivateWindow = 0x0006;
    private const int DisplayChange = 0x007E;
    private const int SettingChange = 0x001A;
    private const int SetWorkArea = 0x002F;
    private const int Moving = 0x0216;
    private const int EnterSizeMove = 0x0231;
    private const int ExitSizeMove = 0x0232;
    private Rectangle _initialGeometry;
    private bool _moved;

    internal event Action? PlacementStarted;
    internal event Action<bool, bool>? PlacementFinished;
    internal event Action? WorkAreaChanged;

    internal Size PreferredSizeAt(int dpi) => new(
        ShelfPlacement.Pixels(400 + Math.Max(0, _store.Settings.FontSize - 13) * 14, dpi),
        ShelfPlacement.Pixels(570, dpi));

    private void InitializeWindowChrome(Control header)
    {
        _heading.Cursor = header.Cursor = Cursors.SizeAll;
        _tips.SetToolTip(_heading, "Drag to move. Release near a side to dock.");
        header.MouseDown += BeginTitleMove;
        _heading.MouseDown += BeginTitleMove;
        Paint += PaintResizeGrip;
        UpdatePlacementMode();
    }

    internal void UpdatePlacementMode()
    {
        _stayOpen.Enabled = !_store.Settings.Floating;
        _tips.SetToolTip(_stayOpen, _store.Settings.Floating
            ? "Floating shelves stay open until hidden."
            : "Keep the docked shelf open when you leave it.");
    }
    private void PaintResizeGrip(object? sender, PaintEventArgs e)
    {
        int right = ClientSize.Width - ShelfPlacement.Pixels(3, DeviceDpi);
        int bottom = ClientSize.Height - ShelfPlacement.Pixels(3, DeviceDpi);
        using var pen = new Pen(_palette.Control);
        for (int stroke = 3; stroke <= 9; stroke += 3)
        {
            int length = ShelfPlacement.Pixels(stroke, DeviceDpi);
            e.Graphics.DrawLine(pen, right - length, bottom, right, bottom - length);
        }
    }
    private void BeginTitleMove(object? sender, MouseEventArgs mouse)
    {
        if (mouse.Button != MouseButtons.Left || sender is not Control source) return;
        var start = source.PointToScreen(mouse.Location);
        ReleaseCapture();
        SendMessage(Handle, NcLeftButtonDown, 2, (start.X & 0xffff) | (start.Y << 16)); // HTCAPTION.
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style |= 0x00040000; // WS_THICKFRAME enables the system sizing loop.
            parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED keeps alpha changes in the compositor.
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == NcCalculate)
        {
            message.Result = IntPtr.Zero;
            return;
        }
        if (message.Msg == NcHitTest)
        {
            long packed = message.LParam.ToInt64();
            var point = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
            int grip = ShelfPlacement.Pixels(7, DeviceDpi);
            bool left = point.X < grip, right = point.X >= ClientSize.Width - grip;
            bool top = point.Y < grip, bottom = point.Y >= ClientSize.Height - grip;
            int hit = top ? left ? 13 : right ? 14 : 12
                : bottom ? left ? 16 : right ? 17 : 15
                : left ? 10 : right ? 11 : 1;
            message.Result = (nint)hit;
            return;
        }
        if (message.Msg == ActivateWindow && (message.WParam.ToInt64() & 0xffff) != 0)
            RememberDestination(message.LParam);
        if (message.Msg == EnterSizeMove)
        {
            _initialGeometry = Bounds;
            _moved = false;
            PlacementStarted?.Invoke();
        }
        else if (message.Msg == Moving) _moved = true;
        base.WndProc(ref message);
        if (message.Msg == ExitSizeMove) PlacementFinished?.Invoke(_moved, Bounds != _initialGeometry);
        if (message.Msg == DisplayChange || (message.Msg == SettingChange && message.WParam == SetWorkArea))
            WorkAreaChanged?.Invoke();
    }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
