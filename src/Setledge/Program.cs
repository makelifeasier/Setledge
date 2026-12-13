using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Setledge;

internal static class Program
{
    [STAThread]
    internal static void Main(string[] args)
    {
        SetDefaultDllDirectories(0x1000);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var isolated = Option(args, "--data-dir");
        var root = Path.GetFullPath(isolated ?? Path.Combine(local, "DropShelf.Native"));
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid + "|" + root.ToUpperInvariant()))[..12]);
        var pipe = "DropShelf.Native." + hash;
        using var gate = new Mutex(false, @"Local\" + pipe);
        bool acquired;
        try { acquired = gate.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out);
                client.Connect(1000);
            }
            catch (TimeoutException) { }
            catch (IOException) { }
            return;
        }

        try
        {
            using var store = new ShelfStore(root, isolated is null ? Path.Combine(local, "DropShelf") : null);
            using var app = new ShelfApplication(store, pipe, isolated is null, isolated is null || args.Contains("--watch"));
            if (args.Contains("--show")) app.OpenManually();
            var marker = Option(args, "--benchmark-ready");
            if (marker is not null) File.WriteAllText(marker, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            Application.Run(app);
        }
        catch (Exception error)
        {
            try
            {
                Directory.CreateDirectory(root);
                File.AppendAllText(Path.Combine(root, "errors.log"), $"{DateTimeOffset.Now:O} {error}\n");
            }
            catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { }
            MessageBox.Show(error.Message, "Setledge", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetDefaultDllDirectories(uint flags);
}

internal sealed class ShelfApplication : ApplicationContext
{
    private readonly ShelfStore _store;
    private readonly ShelfWindow _shelf;
    private readonly ShelfMotion _motion;
    private readonly EdgeDropRail _rail = new();
    private readonly HotkeyWindow _hotkey;
    private readonly BenchmarkWindow? _benchmark;
    private readonly System.Windows.Forms.Timer _hide = new() { Interval = 420 };
    private readonly System.Windows.Forms.Timer _railDwell = new() { Interval = 180 };
    private readonly System.Windows.Forms.Timer _presence = new() { Interval = 40 };
    private readonly NotifyIcon _tray;
    private readonly Icon _icon;
    private readonly DragWatcher? _watcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly bool _integrated;
    private Screen _screen = Screen.FromPoint(Cursor.Position);
    private bool _external;
    private bool _placing;
    private bool _open;
    private bool _manualOpen;
    private bool _retracting;
    private bool _autoRetract;
    private bool _closing;
    private bool _disposed;

    internal ShelfApplication(ShelfStore store, string pipe, bool integrated, bool watch)
    {
        _store = store;
        _integrated = integrated;
        _screen = PreferredScreen();
        _shelf = new ShelfWindow(store)
        {
            StartPosition = FormStartPosition.Manual,
            TopMost = true,
            ShowInTaskbar = !store.Settings.ShowTrayIcon
        };
        _motion = new ShelfMotion(_shelf, PresentAlpha, () =>
        {
            if (_retracting) FinishHide();
        });
        _shelf.HandleCreated += (_, _) => PresentAlpha(_motion.Alpha);
        _shelf.FormClosing += (_, e) =>
        {
            if (_closing || e.CloseReason == CloseReason.WindowsShutDown) return;
            e.Cancel = true;
            HideShelf();
        };
        _shelf.Resize += (_, _) =>
        {
            if (!_closing && _shelf.WindowState == FormWindowState.Minimized && _open) FinishHide();
            else if (!_closing && !_open && !_store.Settings.ShowTrayIcon && _shelf.Visible && _shelf.WindowState == FormWindowState.Normal) OpenManually();
        };
        _shelf.PlacementStarted += () =>
        {
            _placing = true;
            _retracting = false;
            _hide.Stop();
            _motion.Snap(255);
        };
        _shelf.PlacementFinished += FinishPlacement;
        _shelf.HideRequested += () => HideShelf();
        _shelf.SettingsChanged += () =>
        {
            ApplySettings();
            if (_integrated) ApplyStartup(_store.Settings.RunAtLogin);
        };
        _store.Changed += _shelf.RefreshItems;
        _store.SaveFailed += _shelf.Notify;
        _ = _shelf.Handle;
        PresentAlpha(_motion.Alpha);

        _rail.MouseClick += (_, e) =>
        {
            if (!_external && e.Button == MouseButtons.Left)
                OpenShelf(true, Screen.FromPoint(Cursor.Position));
        };
        _rail.DragPresenceChanged += over =>
        {
            _railDwell.Stop();
            if (over && _external && (!_open || _retracting)) _railDwell.Start();
        };
        _railDwell.Tick += (_, _) =>
        {
            _railDwell.Stop();
            if (_external && _rail.IsDropStrip && _rail.Bounds.Contains(Cursor.Position))
                OpenShelf(false, _screen);
        };
        _rail.ItemDropped += item =>
        {
            var count = _store.Items.Count;
            _store.Add(item, pinned: false);
            if (_store.Items.Count == count) return false;
            _shelf.Notify("Added from the edge drop strip.");
            return true;
        };

        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (!KeepOpen()) HideShelf(automatic: true);
        };
        _presence.Tick += (_, _) =>
        {
            if (_retracting && _autoRetract && KeepOpen())
                OpenShelf(false, _screen);
            if (!_open || _retracting || KeepOpen()) _hide.Stop();
            else if (!_hide.Enabled) _hide.Start();
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open shelf", null, (_, _) => OpenManually());
        menu.Items.Add("Clear temporary shelf", null, (_, _) => _shelf.ClearTemporary());
        menu.Items.Add("Add files", null, (_, _) => { OpenManually(); _shelf.AddPaths(false); });
        menu.Items.Add("Add folder", null, (_, _) => { OpenManually(); _shelf.AddPaths(true); });
        if (_integrated)
        {
            var startup = new ToolStripMenuItem("Run at login");
            startup.Click += (_, _) =>
            {
                var enabled = !_store.Settings.RunAtLogin;
                _store.Settings.RunAtLogin = enabled;
                if (_store.Save()) ApplyStartup(enabled);
            };
            menu.Opening += (_, _) => startup.Checked = _store.Settings.RunAtLogin;
            menu.Items.Add(startup);
        }
        menu.Items.Add("Settings", null, (_, _) => { OpenManually(); _shelf.EditSettings(); });
        menu.Items.Add("About Setledge", null, (_, _) =>
        {
            OpenManually();
            _shelf.ShowAbout();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        _tray = new NotifyIcon { Icon = _icon, Text = "Setledge", ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => OpenManually();

        _hotkey = new HotkeyWindow(OpenManually, integrated);
        if (!integrated) _benchmark = new BenchmarkWindow(_shelf.Handle, OpenManually, () => HideShelf(), () => OpenShelf(false, Screen.FromPoint(Cursor.Position)));
        if (watch)
        {
            try { _watcher = new DragWatcher(_shelf, DragStarted, DragEnded, DragMoved, () => _shelf.InternalDrag || _shelf.CollectionDragActive || _placing); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or COMException)
            {
                _shelf.Notify("Drag detection is unavailable. Open the shelf from the edge or tray.");
            }
        }
        _ = _rail.Handle;
        ApplySettings();
        if (_integrated && _store.Settings.RunAtLogin) ApplyStartup(enabled: true);
        _shelf.BeginInvoke(() => PrepareWindow(_shelf));
        _ = ListenAsync(pipe, _stop.Token);
    }

    // Prepare the live drop surfaces while the hidden window is idle.
    private static void PrepareWindow(Control control)
    {
        if (control.IsDisposed) return;
        _ = control.Handle;
        foreach (Control child in control.Controls) PrepareWindow(child);
    }

    internal void OpenManually() => OpenShelf(true, PreferredScreen());

    private Screen PreferredScreen() => ShelfPlacement.FindScreen(
        _store.Settings.Floating ? _store.Settings.FloatingMonitor : _store.Settings.DockMonitor,
        Screen.FromPoint(Cursor.Position));

    private void OpenShelf(bool activate, Screen screen)
    {
        if (_closing || _placing) return;
        if (_store.Settings.Floating) screen = PreferredScreen();
        var previous = NativeMethods.GetForegroundWindow();
        if (previous != 0 && previous != _shelf.Handle && previous != _rail.Handle)
            _shelf.PasteTarget = previous;

        var wasOpen = _open;
        var wasRetracting = _retracting;
        var animate = !activate && !_store.Settings.Floating && NativeMethods.MotionEnabled;
        var previousAlpha = _motion.Alpha;

        _screen = screen;
        _hide.Stop();
        _railDwell.Stop();
        _manualOpen = activate || (wasOpen && _manualOpen);
        _retracting = false;
        _open = true;
        if (_shelf.WindowState != FormWindowState.Normal) _shelf.WindowState = FormWindowState.Normal;

        PositionShelf();
        if (animate && (!wasOpen || wasRetracting))
            _motion.Start(wasRetracting ? previousAlpha : (byte)184, 255, 110);
        else if (!animate)
            _motion.Snap(255);

        // Keep the strip available until the real drop target is on screen.
        if (!_shelf.Visible) _shelf.Show();
        if (_external && _rail.IsDropStrip && _rail.Bounds.Contains(Cursor.Position))
            NativeMethods.KeepDropTargetOnTop(_rail.Handle);
        else
            DismissDropStrip();
        if (activate) _shelf.Activate();
        _presence.Start();
    }
    private void HideShelf(bool automatic = false)
    {
        if (!_open || _closing || _retracting) return;
        _hide.Stop();
        if (!_shelf.Visible || _shelf.WindowState != FormWindowState.Normal || !NativeMethods.MotionEnabled)
        {
            FinishHide();
            return;
        }

        _retracting = true;
        _autoRetract = automatic;
        _motion.Start(_motion.Alpha, 36, 100);
    }

    private void FinishHide()
    {
        _open = false;
        _manualOpen = false;
        _retracting = false;
        _hide.Stop();
        _presence.Stop();
        if (_store.Settings.ShowTrayIcon) _shelf.Hide();
        else _shelf.WindowState = FormWindowState.Minimized;
        _motion.Snap(255);
        PositionRail();
        if (!_open && !_rail.Visible) _rail.Show();
    }

    private bool KeepOpen() => _store.Settings.Floating || _placing || _external || _shelf.WindowPinned || _shelf.Busy ||
        _shelf.Bounds.Contains(Cursor.Position) ||
        (_manualOpen && _shelf.ContainsFocus) || (_rail.Visible && _rail.Bounds.Contains(Cursor.Position));

    private void DragStarted(Point point)
    {
        _external = true;
        DragMoved(point);
    }

    private void DragMoved(Point point)
    {
        if (!_external) return;
        if (_retracting)
        {
            OpenShelf(false, _screen);
            return;
        }
        if (_open)
        {
            if (_rail.Visible && !_rail.Bounds.Contains(point)) DismissDropStrip();
            return;
        }

        var screen = Screen.FromPoint(point);
        var monitorChanged = screen.DeviceName != _screen.DeviceName;
        _screen = screen;
        var area = screen.WorkingArea;
        var edge = _store.Settings.DockEdge == "Left" ? area.Left : area.Right - 1;
        var show = _store.Settings.Behavior == "SnapOnDragStart" || _rail.IsDropStrip ||
            Math.Abs(edge - point.X) <= ShelfPlacement.Pixels(150, ShelfPlacement.Dpi(screen));
        if (show != _rail.IsDropStrip) SetDropStrip(show);
        else if (monitorChanged) PositionRail();
    }

    private void DragEnded()
    {
        _external = false;
        if (_open) DismissDropStrip();
        else SetDropStrip(false);
    }

    private void DismissDropStrip()
    {
        _rail.Hide();
        SetDropStrip(false);
    }

    private void SetDropStrip(bool active)
    {
        _railDwell.Stop();
        if (_rail.IsDropStrip == active) return;
        _rail.UpdateAppearance(_store.Settings.Theme, active);
        PositionRail();
        if (!_open && !_rail.Visible) _rail.Show();
    }
    private void ApplySettings()
    {
        _tray.Visible = _store.Settings.ShowTrayIcon;
        _shelf.ShowInTaskbar = !_store.Settings.ShowTrayIcon;
        if (!_open && _store.Settings.ShowTrayIcon) _shelf.Hide();
        if (!_open && !_store.Settings.ShowTrayIcon)
        {
            _shelf.WindowState = FormWindowState.Minimized;
            _shelf.Show();
        }
        _rail.UpdateAppearance(_store.Settings.Theme, _rail.IsDropStrip);
        Position();
        if (!_open && !_rail.Visible) _rail.Show();
    }

    private void Position()
    {
        PositionShelf();
        PositionRail();
    }

    private void PositionShelf()
    {
        var destination = DockBounds();
        if (_shelf.WindowState == FormWindowState.Normal && _shelf.Bounds != destination)
            _shelf.Bounds = destination;
    }

    private void PresentAlpha(byte alpha)
    {
        if (_shelf.IsHandleCreated)
            NativeMethods.SetLayeredWindowAttributes(_shelf.Handle, 0, alpha, 2); // LWA_ALPHA.
    }
    private Rectangle DockBounds()
    {
        var area = _screen.WorkingArea;
        var settings = _store.Settings;
        var dpi = ShelfPlacement.Dpi(_screen);
        if (settings.Floating && settings.FloatingWindows.TryGetValue(_screen.DeviceName, out var floating))
            return ShelfPlacement.Restore(floating, area, dpi);

        var preferred = _shelf.PreferredSizeAt(dpi);
        var docked = settings.DockedWindows.TryGetValue(_screen.DeviceName, out var stored)
            ? ShelfPlacement.Restore(stored, area, dpi)
            : new Rectangle(area.Location, preferred);
        var width = Math.Min(docked.Width, Math.Max(1, area.Width - 16));
        var height = Math.Min(docked.Height, Math.Max(1, area.Height - 16));
        var x = settings.DockEdge == "Left" ? area.Left : area.Right - width;
        var y = stored is null ? Offset(area, height, margin: 8) : Math.Clamp(docked.Y, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    private void FinishPlacement(bool moved, bool changed)
    {
        _placing = false;
        if (!changed || _closing) return;

        var bounds = _shelf.Bounds;
        _screen = Screen.FromRectangle(bounds);
        var area = _screen.WorkingArea;
        var dpi = ShelfPlacement.Dpi(_screen);
        var settings = _store.Settings;
        if (moved)
        {
            var edge = ShelfPlacement.SnapEdge(bounds, area, dpi);
            settings.Floating = edge is null;
            if (edge is not null) settings.DockEdge = edge;
        }

        var geometry = ShelfPlacement.Remember(ShelfPlacement.KeepVisible(bounds, area), area, dpi);
        if (settings.Floating)
        {
            settings.FloatingMonitor = _screen.DeviceName;
            settings.FloatingWindows[_screen.DeviceName] = geometry;
        }
        else
        {
            settings.DockMonitor = _screen.DeviceName;
            settings.DockedWindows[_screen.DeviceName] = geometry;
        }
        _shelf.UpdatePlacementMode();
        _store.Save();
        Position();
    }
    private void PositionRail()
    {
        var area = _screen.WorkingArea;
        var active = _rail.IsDropStrip;
        var dpi = ShelfPlacement.Dpi(_screen);
        var width = Math.Min(active ? ShelfPlacement.Pixels(92, dpi) : 8, area.Width);
        var height = Math.Min(active ? ShelfPlacement.Pixels(110, dpi) : 116, area.Height);
        _rail.Bounds = ShelfPlacement.RailBounds(area, DockBounds().Top, width, height,
            left: _store.Settings.DockEdge == "Left");
    }
    private int Offset(Rectangle area, int height, int margin)
    {
        var max = Math.Max(margin, area.Height - height - margin);
        var offset = _store.Settings.EdgeOffset < 0 ? (area.Height - height) / 2 : _store.Settings.EdgeOffset;
        return area.Top + Math.Clamp(offset, margin, max);
    }

    private async Task ListenAsync(string name, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                if (!_closing && _shelf.IsHandleCreated) _shelf.BeginInvoke(OpenManually);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or InvalidOperationException)
            {
                try { await Task.Delay(200, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private void ApplyStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) key.SetValue("DropShelf.Native", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("DropShelf.Native", false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        {
            _shelf.Notify("Windows did not allow changes to startup settings.");
        }
    }

    protected override void ExitThreadCore()
    {
        _closing = true;
        _shelf.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        // Application.Run and the surrounding using scope can both dispose the context.
        if (_disposed) return;
        if (disposing)
        {
            _closing = true;
            _disposed = true;
            _stop.Cancel();
            _stop.Dispose();
            _store.Changed -= _shelf.RefreshItems;
            _store.SaveFailed -= _shelf.Notify;
            _watcher?.Dispose();
            _hotkey.Dispose();
            _benchmark?.ReleaseHandle();
            _presence.Dispose();
            _railDwell.Dispose();
            _hide.Dispose();
            _motion.Dispose();
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
            _icon.Dispose();
            _rail.Dispose();
            _shelf.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class BenchmarkWindow : NativeWindow
    {
        private readonly Action _show;
        private readonly Action _hide;
        private readonly Action _showWithoutActivation;

        internal BenchmarkWindow(nint window, Action show, Action hide, Action showWithoutActivation)
        {
            _show = show;
            _hide = hide;
            _showWithoutActivation = showWithoutActivation;
            AssignHandle(window);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x8055) _show();
            else if (message.Msg == 0x8056) _hide();
            else if (message.Msg == 0x8058) _showWithoutActivation();

            else base.WndProc(ref message);
        }


    }
    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private readonly Action _open;

        internal HotkeyWindow(Action open, bool register)
        {
            _open = open;
            if (!register) return;
            CreateHandle(new CreateParams { Parent = (nint)(-3) });
            if (!NativeMethods.RegisterHotKey(Handle, 1, 0x4006, 0x59))
                NativeMethods.RegisterHotKey(Handle, 1, 0x4006, 0x55);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312) _open();
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            NativeMethods.UnregisterHotKey(Handle, 1);
            DestroyHandle();
        }
    }
}

internal static class NativeMethods
{
    internal static bool MotionEnabled => SystemInformation.IsMenuAnimationEnabled &&
        (!SystemParametersInfo(0x1042, 0, out var enabled, 0) || enabled);

    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(
        uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    internal static void KeepDropTargetOnTop(nint window) =>
        SetWindowPos(window, -1, 0, 0, 0, 0, 0x0013); // Topmost, without moving, resizing or activating.

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")] internal static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint window, int id);
}
