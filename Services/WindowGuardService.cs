using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Keeps app windows from sitting under a menu bar. Windows that respect the work area never need this, but some apps
/// restore a saved position at y = 0, place themselves explicitly, or get dragged up by the user.
/// Event driven: WinEvents for show, restore, move/size end and location changes of top-level windows; the actual
/// check runs once per burst on the UI thread. Never touches full-screen, topmost, tool or excluded windows, and never
/// moves a window while the user is dragging it.
/// </summary>
internal sealed class WindowGuardService : IDisposable
{
    private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
    private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;

    /// <summary>Windows being minimized or restored (animation running): not judged until this tick count.</summary>
    private readonly Dictionary<IntPtr, long> _settling = [];
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const int OBJID_WINDOW = 0;
    private const int GWL_STYLE = -16;
    private const long WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const int VK_LBUTTON = 0x01;

    private readonly Dispatcher _dispatcher;
    private readonly Func<string, int?> _barBottom;
    private readonly WinEventProc _proc;
    private readonly List<IntPtr> _hooks = [];
    private readonly HashSet<IntPtr> _pending = [];
    private readonly Dictionary<IntPtr, (DateTime Since, int Count)> _corrections = [];
    private readonly Dictionary<uint, string> _exeNames = [];
    private readonly DispatcherTimer _timer;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _dragging;
    private int _buttonRetries;

    /// <param name="barBottom">Monitor device name → physical bottom edge of the bar on it, or null (no bar / full screen).</param>
    public WindowGuardService(Dispatcher dispatcher, Func<string, int?> barBottom)
    {
        _dispatcher = dispatcher;
        _barBottom = barBottom;
        _proc = OnWinEvent;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(80) };
        _timer.Tick += (_, _) => Flush();
    }

    public bool IsRunning => _hooks.Count > 0;

    /// <summary>Lower-case executable names (with or without ".exe") that are never moved.</summary>
    public void SetExclusions(IEnumerable<string> names) =>
        _excluded = new HashSet<string>(names.Select(n => n.Trim()).Where(n => n.Length > 0)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n), StringComparer.OrdinalIgnoreCase);

    public void Start()
    {
        if (IsRunning) return;
        const uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
        foreach (var (min, max) in new[]
                 {
                     (EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND),
                     (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
                     (EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW),
                     (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
                 })
        {
            var hook = SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0, flags);
            if (hook != IntPtr.Zero) _hooks.Add(hook);
        }
        Log.Info("Window guard started");
        Sweep();
    }

    public void Stop()
    {
        if (!IsRunning) return;
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        _timer.Stop();
        _pending.Clear();
        Log.Info("Window guard stopped");
    }

    /// <summary>Checks every top-level window once (start-up, after the bar was re-registered).</summary>
    public void Sweep()
    {
        if (!IsRunning) return;
        EnumWindows((hwnd, _) =>
        {
            _pending.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        _timer.Stop();
        _timer.Start();
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (Log.TraceEnabled) CountEvent(eventType == EVENT_OBJECT_LOCATIONCHANGE && (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW) ? "location (cursor/caret)" : $"0x{eventType:X}");
        // Cursor and caret location changes arrive here too (hwnd 0 / other object ids): drop them first, cheaply.
        if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != 0) return;
        switch (eventType)
        {
            case EVENT_SYSTEM_MOVESIZESTART:
                _dragging = hwnd;
                return;
            case EVENT_SYSTEM_MOVESIZEEND:
                if (_dragging == hwnd) _dragging = IntPtr.Zero;
                break;
            case EVENT_OBJECT_LOCATIONCHANGE when hwnd == _dragging:
                return;
            case EVENT_SYSTEM_MINIMIZESTART or EVENT_SYSTEM_MINIMIZEEND:
                // Minimizing or restoring: the position is only meaningful once the animation has finished.
                _settling[hwnd] = Environment.TickCount64 + 700;
                break;
        }
        if (_pending.Add(hwnd) && !_timer.IsEnabled) _timer.Start();
    }

    private readonly Dictionary<string, int> _eventCounts = [];
    private DateTime _countSince = DateTime.UtcNow;

    /// <summary>Debug logging only: how many WinEvents reach the guard, per kind, every 30 s.</summary>
    private void CountEvent(string kind)
    {
        _eventCounts[kind] = _eventCounts.GetValueOrDefault(kind) + 1;
        if (DateTime.UtcNow - _countSince < TimeSpan.FromSeconds(30)) return;
        Log.Trace("Window guard events in 30 s: " + string.Join(", ", _eventCounts.Select(c => $"{c.Key}={c.Value}")));
        _eventCounts.Clear();
        _countSince = DateTime.UtcNow;
    }

    private void Flush()
    {
        _timer.Stop();
        if (_pending.Count == 0) return;
        // A pressed left button means a drag that has not reported MOVESIZESTART yet (custom title bars) or a
        // snap in progress: look again once it is released.
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 && _buttonRetries++ < 100)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(250);
            _timer.Start();
            return;
        }
        _buttonRetries = 0;
        _timer.Interval = TimeSpan.FromMilliseconds(80);
        var batch = _pending.ToArray();
        _pending.Clear();
        long now = Environment.TickCount64;
        foreach (var hwnd in batch)
        {
            if (_settling.TryGetValue(hwnd, out long until))
            {
                if (now < until)
                {
                    // Still in its minimize/restore transition: look again when it has settled.
                    _pending.Add(hwnd);
                    _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(80, until - now));
                    _timer.Start();
                    continue;
                }
                _settling.Remove(hwnd);
            }
            try
            {
                Check(hwnd);
            }
            catch (Exception ex)
            {
                Log.Error("Window guard check failed", ex);
            }
        }
    }

    private void Check(IntPtr hwnd)
    {
        if (hwnd == _dragging || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return;
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;

        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((style & WS_CHILD) != 0) return;
        // Real app windows have a caption or a sizing frame; menus, tooltips, splash screens and popups do not.
        if ((style & WS_CAPTION) != WS_CAPTION && (style & WS_THICKFRAME) == 0) return;
        if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE)) != 0) return;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid || pid == 0) return;

        var frame = FrameOf(hwnd);
        var monitor = MonitorInfoOf(hwnd);
        if (monitor is null) return;
        var (bounds, work, device) = monitor.Value;
        if (_barBottom(device) is not { } barBottom) return;
        if (frame.Top >= barBottom || frame.Bottom <= bounds.Top) return;
        if (frame.Right <= bounds.Left || frame.Left >= bounds.Right) return;
        // Real full-screen apps and games cover the whole monitor: leave them alone.
        if (frame.Left <= bounds.Left && frame.Top <= bounds.Top && frame.Right >= bounds.Right && frame.Bottom >= bounds.Bottom) return;

        string exe = ExeName(pid);
        if (_excluded.Contains(exe)) return;

        if (IsZoomed(hwnd) || IsArranged(hwnd))
        {
            // Windows lays maximized and snapped windows out inside the work area, so if one overlaps the bar the
            // reservation is what is missing. (Their DWM frame is also unreliable: Notepad reports a frame above the
            // work area while correctly maximized.) Repair the reservation instead of fighting the window manager.
            if (work.Top < barBottom)
            {
                Log.Info($"Window guard: {exe} is maximized or snapped and the work area starts at {work.Top}; verifying the AppBar");
                App.VerifyBars();
            }
            return;
        }

        if (!AllowCorrection(hwnd))
            return;

        // Move it down, never resize it: its size is the app's (or the user's) choice, not ours.
        if (IsIconic(hwnd) || IsZoomed(hwnd)) return; // state changed since the checks above
        GetWindowRect(hwnd, out var rect);
        int dy = barBottom - frame.Top;
        SetWindowPos(hwnd, IntPtr.Zero, rect.Left, rect.Top + dy, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        Log.Info($"Window guard: {exe} top {frame.Top} was under the bar (bottom {barBottom}); moved down {dy} px");
    }

    /// <summary>At most three corrections per window per 10 s: an app that keeps moving back wins (no fight).</summary>
    private bool AllowCorrection(IntPtr hwnd)
    {
        var now = DateTime.UtcNow;
        if (_corrections.Count > 200)
            foreach (var stale in _corrections.Where(c => now - c.Value.Since > TimeSpan.FromMinutes(1)).Select(c => c.Key).ToList())
                _corrections.Remove(stale);
        if (!_corrections.TryGetValue(hwnd, out var entry) || now - entry.Since > TimeSpan.FromSeconds(10))
            entry = (now, 0);
        if (entry.Count >= 3)
        {
            if (entry.Count == 3) Log.Info($"Window guard: window 0x{hwnd:X} keeps moving under the bar; leaving it alone");
            _corrections[hwnd] = (entry.Since, 4);
            return false;
        }
        _corrections[hwnd] = (entry.Since, entry.Count + 1);
        return true;
    }

    private static RECT FrameOf(IntPtr hwnd)
    {
        if (DwmGetFrame(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0) return frame;
        GetWindowRect(hwnd, out frame);
        return frame;
    }

    private static (RECT Bounds, RECT Work, string Device)? MonitorInfoOf(IntPtr hwnd)
    {
        var handle = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(handle, ref info)) return null;
        return (info.rcMonitor, info.rcWork, info.szDevice);
    }

    private string ExeName(uint pid)
    {
        if (_exeNames.TryGetValue(pid, out var name)) return name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch
        {
            name = "";
        }
        if (_exeNames.Count > 500) _exeNames.Clear();
        _exeNames[pid] = name;
        return name;
    }

    private static bool _arrangedMissing;

    /// <summary>Snapped (arranged) windows: user32!IsWindowArranged exists on Windows 10 1903+ but is not in the SDK.</summary>
    private static bool IsArranged(IntPtr hwnd)
    {
        if (_arrangedMissing) return false;
        try
        {
            return IsWindowArranged(hwnd);
        }
        catch (EntryPointNotFoundException)
        {
            _arrangedMissing = true;
            return false;
        }
    }

    public void Dispose() => Stop();

    [DllImport("user32.dll")]
    private static extern bool IsWindowArranged(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetFrame(IntPtr hwnd, int attribute, out RECT value, int size);
}
