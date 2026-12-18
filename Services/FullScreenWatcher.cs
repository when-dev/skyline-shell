using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Which monitor, if any, has a full-screen window in front (a video, game or presentation). The bar and the dock step
/// aside for it. Explorer's ABN_FULLSCREENAPP is not enough on its own: Explorer works it out through its own
/// taskbar, which is hidden while the dock replaces it, and a browser going full screen (YouTube) keeps the same window
/// and only resizes it, so no foreground change happens either. Event driven: EVENT_SYSTEM_FOREGROUND, and
/// EVENT_OBJECT_LOCATIONCHANGE for the foreground app's process only (re-hooked when the foreground app changes).
/// </summary>
internal static class FullScreenWatcher
{
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const int OBJID_WINDOW = 0;

    private static WinEventProc? _foregroundProc, _locationProc;
    private static IntPtr _foregroundHook, _locationHook;
    private static uint _locationPid;
    private static IntPtr _foreground;
    private static RECT? _monitor; // bounds of the monitor with a full-screen window in front

    /// <summary>Raised on the UI thread when the full-screen monitor changes.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (_foregroundHook != IntPtr.Zero) return;
        _foregroundProc = (_, _, hwnd, _, _, _, _) => OnForeground(hwnd);
        _locationProc = (_, _, hwnd, idObject, idChild, _, _) =>
        {
            // Cursor and caret moves arrive here too: only the foreground window itself matters.
            if (hwnd == _foreground && idObject == OBJID_WINDOW && idChild == 0) Evaluate();
        };
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _foregroundProc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        OnForeground(GetForegroundWindow());
    }

    /// <summary>True when a full-screen window is in front on the monitor with these physical bounds.</summary>
    public static bool CoversMonitor(RECT bounds) =>
        _monitor is { } m && m.Left == bounds.Left && m.Top == bounds.Top && m.Right == bounds.Right && m.Bottom == bounds.Bottom;

    private static void OnForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return; // our own panel or Preferences: keep the current state
        _foreground = hwnd;
        if (pid != _locationPid)
        {
            if (_locationHook != IntPtr.Zero) UnhookWinEvent(_locationHook);
            _locationHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _locationProc!, pid, 0,
                WINEVENT_OUTOFCONTEXT);
            _locationPid = pid;
        }
        Evaluate();
    }

    private static void Evaluate()
    {
        RECT? monitor = null;
        if (IsWindowVisible(_foreground) && !IsShell(_foreground) && WindowActions.IsFullScreen(_foreground)
            && GetWindowRect(_foreground, out var rect))
            monitor = MonitorHelper.FromPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2)?.Bounds;
        if (Equals(monitor, _monitor)) return;
        _monitor = monitor;
        Log.Trace(monitor is null ? "Full screen: none" : "Full screen: a window covers a monitor");
        Changed?.Invoke();
    }

    private static bool IsShell(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }
}
