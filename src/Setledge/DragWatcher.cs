using System.ComponentModel;
using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using Timer = System.Windows.Forms.Timer;

namespace Setledge;

internal sealed class DragWatcher : IDisposable
{
    private const int MouseHook = 14;
    private const int KeyboardHook = 13;
    private const int MouseMove = 0x0200;
    private const int LeftButtonDown = 0x0201;
    private const int LeftButtonUp = 0x0202;
    private const int KeyDown = 0x0100;
    private const int SystemKeyDown = 0x0104;
    private const int Escape = 0x1B;
    private const int ProbeLifetime = 180;
    private const int DropGracePeriod = 35;
    private const uint NoActivate = 0x0010;
    private const uint Show = 0x0040;
    private const uint Hide = 0x0080;

    private readonly Control _dispatcher;
    private readonly Action<Point> _onStart;
    private readonly Action _onEnd;
    private readonly Action<Point> _onMove;
    private readonly Func<bool> _internalDrag;
    private readonly Timer _timer = new();
    private readonly ProbeWindow _window = new();
    private readonly HookCallback _mouseCallback;
    private readonly HookCallback _keyboardCallback;
    private readonly ProbeDropTarget _dropTarget;
    private readonly Size _dragSize;
    private nint _mouseHook;
    private nint _keyboardHook;
    private Point _press;
    private Point _position;
    private int _gesture;
    private bool _buttonDown;
    private bool _candidate;
    private bool _dragging;
    private bool _probeVisible;
    private bool _movePosted;
    private bool _registered;
    private bool _disposed;

    internal DragWatcher(Control dispatcher, Action<Point> onStart, Action onEnd, Action<Point> onMove, Func<bool> internalDrag)
    {
        _dispatcher = dispatcher;
        _onStart = onStart;
        _onEnd = onEnd;
        _onMove = onMove;
        _internalDrag = internalDrag;
        _mouseCallback = MouseProc;
        _keyboardCallback = KeyboardProc;
        _dropTarget = new ProbeDropTarget(this);
        _dragSize = SystemInformation.DragSize;
        _ = dispatcher.Handle;

        try
        {
            if (Application.OleRequired() != ApartmentState.STA)
                throw new InvalidOperationException("Drag detection requires an STA thread.");

            _window.CreateHandle(new CreateParams
            {
                Caption = "Setledge Drag Detection",
                Style = unchecked((int)0x80000000), // WS_POPUP
                ExStyle = 0x08080088 // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            });
            if (!SetLayeredWindowAttributes(_window.Handle, 0, 1, 2))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            Marshal.ThrowExceptionForHR(RegisterDragDrop(_window.Handle, _dropTarget));
            _registered = true;

            _timer.Tick += OnTimer;
            _mouseHook = SetWindowsHookEx(MouseHook, _mouseCallback, GetModuleHandle(null), 0);
            if (_mouseHook == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private nint MouseProc(int code, nint message, nint data)
    {
        if (code >= 0 && !_disposed)
        {
            switch ((int)message)
            {
                case LeftButtonDown:
                    _gesture++;
                    if (_dragging || _probeVisible)
                        Post(Finish);
                    _press = GetPoint(data);
                    _buttonDown = true;
                    _candidate = false;
                    break;

                case LeftButtonUp when _buttonDown:
                    _buttonDown = false;
                    int releaseGesture = _gesture;
                    Post(() => Release(releaseGesture));
                    break;

                case MouseMove when _buttonDown:
                    OnMouseMove(data);
                    break;
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    private nint KeyboardProc(int code, nint message, nint data)
    {
        if (code >= 0 && (message == KeyDown || message == SystemKeyDown) && Marshal.ReadInt32(data) == Escape)
        {
            int gesture = _gesture;
            _buttonDown = false;
            Post(() =>
            {
                if (_gesture == gesture)
                    Finish();
            });
        }

        return CallNextHookEx(0, code, message, data);
    }

    private void OnMouseMove(nint data)
    {
        if (_dragging)
        {
            _position = GetPoint(data);
            if (_movePosted)
                return;

            _movePosted = true;
            Post(() =>
            {
                _movePosted = false;
                if (_dragging && _buttonDown)
                    _onMove(_position);
            });
            return;
        }

        if (_candidate)
            return;

        var point = GetPoint(data);
        if (Math.Abs(point.X - _press.X) < Math.Max(4, _dragSize.Width / 2)
            && Math.Abs(point.Y - _press.Y) < Math.Max(4, _dragSize.Height / 2))
            return;

        _candidate = true;
        int gesture = _gesture;
        Post(() => ShowProbe(gesture));
    }

    private void ShowProbe(int gesture)
    {
        if (_gesture != gesture || !_buttonDown || _internalDrag())
            return;

        // The probe is for drags from other apps. Never put it above our own
        // tabs, controls or resize handles while a press becomes a gesture.
        GetWindowThreadProcessId(WindowFromPoint(_press), out var source);
        if (source == (uint)Environment.ProcessId) return;

        var desktop = SystemInformation.VirtualScreen;
        if (SetWindowPos(_window.Handle, -1, desktop.X, desktop.Y, desktop.Width, desktop.Height, NoActivate | Show))
        {
            _probeVisible = true;
            _keyboardHook = SetWindowsHookEx(KeyboardHook, _keyboardCallback, GetModuleHandle(null), 0);
            StartTimer(ProbeLifetime);
        }
    }

    private void Confirm(Point point)
    {
        int gesture = _gesture;
        Post(() =>
        {
            if (_gesture != gesture || !_buttonDown || _dragging || _internalDrag())
                return;

            _dragging = true;
            _timer.Stop();
            HideProbe();
            _onStart(point);
        });
    }

    private void Release(int gesture)
    {
        if (_gesture != gesture)
            return;

        if (_dragging)
        {
            // The low-level hook runs before OLE handles the button-up and delivers the drop.
            StartTimer(DropGracePeriod);
        }
        else
        {
            Finish();
        }
    }

    private void StartTimer(int interval)
    {
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
    }

    private void OnTimer(object? sender, EventArgs e) => Finish();

    private void Finish()
    {
        _timer.Stop();
        HideProbe();
        RemoveKeyboardHook();

        if (_dragging)
        {
            _dragging = false;
            _onEnd();
        }
    }

    private void HideProbe()
    {
        const uint NoMoveOrResizeOrZOrder = 0x0007;
        if (_probeVisible && _window.Handle != 0)
        {
            SetWindowPos(_window.Handle, 0, 0, 0, 0, 0, NoActivate | Hide | NoMoveOrResizeOrZOrder);
            _probeVisible = false;
        }
    }

    private void RemoveKeyboardHook()
    {
        if (_keyboardHook == 0)
            return;

        UnhookWindowsHookEx(_keyboardHook);
        _keyboardHook = 0;
    }

    private void Post(Action callback)
    {
        if (_disposed)
            return;

        try
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                    callback();
            });
        }
        catch (InvalidOperationException)
        {
            // The destination control can lose its handle while the application exits.
        }
    }

    private static Point GetPoint(nint data) => new(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_mouseHook != 0)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }

        RemoveKeyboardHook();
        _timer.Dispose();
        if (_registered)
            RevokeDragDrop(_window.Handle);
        if (_window.Handle != 0)
            _window.DestroyHandle();
    }

    private sealed class ProbeWindow : NativeWindow
    {
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X;
        public int Y;
    }

    [ComVisible(true)]
    [Guid("00000122-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig]
        int DragEnter([MarshalAs(UnmanagedType.Interface)] ComDataObject? data, uint keyState, ScreenPoint point, ref uint effect);

        [PreserveSig]
        int DragOver(uint keyState, ScreenPoint point, ref uint effect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int Drop([MarshalAs(UnmanagedType.Interface)] ComDataObject? data, uint keyState, ScreenPoint point, ref uint effect);
    }

    private sealed class ProbeDropTarget(DragWatcher owner) : IDropTarget
    {
        public int DragEnter(ComDataObject? data, uint keyState, ScreenPoint point, ref uint effect)
        {
            effect = 0;
            if (OleTransfer.CanReadNative(data))
                owner.Confirm(new Point(point.X, point.Y));

            return 0;
        }

        public int DragOver(uint keyState, ScreenPoint point, ref uint effect)
        {
            effect = 0;
            return 0;
        }

        public int DragLeave() => 0;

        public int Drop(ComDataObject? data, uint keyState, ScreenPoint point, ref uint effect) =>
            DragOver(keyState, point, ref effect);
    }

    private delegate nint HookCallback(int code, nint message, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hook, HookCallback callback, nint module, uint thread);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(nint window, [MarshalAs(UnmanagedType.Interface)] IDropTarget target);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(nint window);
}
