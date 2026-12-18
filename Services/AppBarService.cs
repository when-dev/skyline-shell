using System.Runtime.InteropServices;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Registers a window as a top-edge shell AppBar so maximized windows stop below it.
/// Every registration is tracked statically so crash handlers can release the reserved work area.
/// </summary>
internal sealed class AppBarService : IDisposable
{
    private static readonly List<IntPtr> Registered = [];
    private static readonly uint CallbackMessage = RegisterWindowMessage("SkylineShell.AppBarNotify");

    private readonly IntPtr _hwnd;
    private readonly uint _edge;
    private readonly bool _moveWindow;
    private RECT _monitor;
    private int _height;
    private bool _registered;
    private bool _positioning;

    /// <param name="edge">ABE_TOP (menu bar) or ABE_BOTTOM (dock).</param>
    /// <param name="moveWindow">False when the window is smaller than the reserved strip (the floating dock).</param>
    public AppBarService(IntPtr hwnd, uint edge = ABE_TOP, bool moveWindow = true)
    {
        _hwnd = hwnd;
        _edge = edge;
        _moveWindow = moveWindow;
    }

    /// <summary>Wraps every SHAppBarMessage call (set by the tray host so requests reach explorer directly).</summary>
    public static Action<Action>? CallScope { get; set; }

    private static UIntPtr Send(uint message, ref APPBARDATA data)
    {
        var copy = data;
        UIntPtr result = UIntPtr.Zero;
        if (CallScope is { } scope) scope(() => result = SHAppBarMessage(message, ref copy));
        else result = SHAppBarMessage(message, ref copy);
        data = copy;
        return result;
    }

    /// <summary>Any SHAppBarMessage, routed to explorer even while Skyline Shell hosts the tray.</summary>
    internal static UIntPtr SendMessage(uint message, ref APPBARDATA data) => Send(message, ref data);

    /// <summary>Raised when a full-screen app opens (true) or closes (false) on this bar's monitor.</summary>
    public event Action<bool>? FullScreenChanged;

    /// <summary>
    /// A full-screen window is in front: repositioning (ABN_POSCHANGED arrives as the window goes full screen) must not
    /// raise the bar above it again.
    /// </summary>
    public bool StayBehind { get; set; }

    public void Register()
    {
        if (_registered) return;
        var data = NewData();
        data.uCallbackMessage = CallbackMessage;
        Send(ABM_NEW, ref data);
        _registered = true;
        lock (Registered) Registered.Add(_hwnd);
    }

    public void SetPosition(MonitorInfo monitor, int heightPx)
    {
        _monitor = monitor.Bounds;
        _height = heightPx;
        if (heightPx <= 0 && _registered)
        {
            // No reservation (dock overlay / auto-hide): stay registered for full-screen notifications only.
            var data = NewData();
            data.uEdge = _edge;
            data.rc = new RECT { Left = _monitor.Left, Top = _monitor.Bottom, Right = _monitor.Right, Bottom = _monitor.Bottom };
            Send(ABM_SETPOS, ref data);
            return;
        }
        Reapply();
    }

    /// <summary>Physical bottom edge of the reserved strip.</summary>
    public int Bottom => _monitor.Top + _height;

    /// <summary>
    /// Display, DPI or power change: explorer may have dropped the registration without telling us. ABM_NEW is a no-op
    /// for a bar explorer still knows, so sending it again is safe; then the position is negotiated again.
    /// </summary>
    public void Renew()
    {
        if (_height <= 0) return;
        var data = NewData();
        data.uCallbackMessage = CallbackMessage;
        bool added = Send(ABM_NEW, ref data) != UIntPtr.Zero;
        if (added) Log.Info("AppBar registration was missing; registered again");
        _registered = true;
        lock (Registered)
            if (!Registered.Contains(_hwnd)) Registered.Add(_hwnd);
        Reapply();
    }

    /// <summary>True when the monitor's work area really starts below the bar (SPI_GETWORKAREA for the primary monitor).</summary>
    public bool WorkAreaIsReserved()
    {
        var work = WorkAreaOf(_monitor);
        return work.Top >= Bottom;
    }

    private static RECT WorkAreaOf(RECT monitorBounds)
    {
        var handle = MonitorFromPoint(new POINT { X = monitorBounds.Left + 1, Y = monitorBounds.Top + 1 }, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(handle, ref info)) return monitorBounds;
        if ((info.dwFlags & MONITORINFOF_PRIMARY) != 0 && SystemParametersInfo(SPI_GETWORKAREA, 0, out RECT primary, 0))
            return primary;
        return info.rcWork;
    }

    public void Reapply()
    {
        if (_positioning || _height <= 0) return;
        _positioning = true;
        try
        {
            Register();
            var data = NewData();
            data.uEdge = _edge;
            data.rc = _edge == ABE_BOTTOM
                ? new RECT { Left = _monitor.Left, Top = _monitor.Bottom - _height, Right = _monitor.Right, Bottom = _monitor.Bottom }
                : new RECT { Left = _monitor.Left, Top = _monitor.Top, Right = _monitor.Right, Bottom = _monitor.Top + _height };
            Send(ABM_QUERYPOS, ref data);
            if (_edge == ABE_BOTTOM) data.rc.Top = data.rc.Bottom - _height;
            else data.rc.Bottom = data.rc.Top + _height;
            Send(ABM_SETPOS, ref data);
            if (!_moveWindow) return;
            SetWindowPos(_hwnd, StayBehind ? IntPtr.Zero : HWND_TOPMOST, data.rc.Left, data.rc.Top, data.rc.Width, _height,
                SWP_NOACTIVATE | (StayBehind ? SWP_NOZORDER : 0));
            // Explorer updates the work area synchronously inside ABM_SETPOS; check that it really did.
            if (!WorkAreaIsReserved())
                Log.Info($"AppBar set to {data.rc.Top}..{data.rc.Top + _height} but the work area starts at {WorkAreaOf(_monitor).Top}");
        }
        finally
        {
            _positioning = false;
        }
    }

    /// <summary>Explorer restarted: the old registration is gone, register again.</summary>
    public void OnTaskbarCreated()
    {
        _registered = false;
        lock (Registered) Registered.Remove(_hwnd);
        Reapply();
    }

    /// <summary>Handles AppBar-related messages. Returns true when the message was consumed.</summary>
    public bool HandleMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)wParam)
            {
                case ABN_POSCHANGED:
                    Reapply();
                    break;
                case ABN_FULLSCREENAPP:
                    FullScreenChanged?.Invoke(lParam != IntPtr.Zero);
                    break;
            }
            return true;
        }

        if (!_registered) return false;
        if (msg == WM_ACTIVATE)
        {
            var data = NewData();
            Send(ABM_ACTIVATE, ref data);
        }
        else if (msg == WM_WINDOWPOSCHANGED)
        {
            var data = NewData();
            Send(ABM_WINDOWPOSCHANGED, ref data);
        }
        return false;
    }

    public void Unregister()
    {
        if (!_registered) return;
        Remove(_hwnd);
        _registered = false;
        lock (Registered) Registered.Remove(_hwnd);
    }

    public void Dispose() => Unregister();

    /// <summary>Releases every reservation this process made. Safe to call from crash handlers.</summary>
    public static void RemoveAll()
    {
        IntPtr[] handles;
        lock (Registered)
        {
            handles = [.. Registered];
            Registered.Clear();
        }
        foreach (var hwnd in handles) Remove(hwnd);
    }

    private static void Remove(IntPtr hwnd)
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = hwnd };
        Send(ABM_REMOVE, ref data);
    }

    private const uint SPI_GETWORKAREA = 0x0030;

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out RECT value, uint winIni);

    private APPBARDATA NewData() => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd };
}
