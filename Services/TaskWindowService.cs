using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Interop;
using System.Windows.Threading;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>A taskbar-style top-level window and the app it belongs to.</summary>
internal sealed class TaskWindow
{
    public required IntPtr Hwnd { get; init; }
    public uint ProcessId { get; set; }
    public string? ExePath { get; set; }

    /// <summary>Explicit window AUMID, else the packaged app's AUMID, else null.</summary>
    public string? Aumid { get; set; }

    /// <summary>UWP frame whose app window was not attached yet: resolve again on the next refresh.</summary>
    public bool Unresolved { get; set; }

    public string Title { get; set; } = "";
    public bool Attention { get; set; }

    /// <summary>Unread count parsed from titles like "Telegram (3)" or "(3) Inbox"; null when none.</summary>
    public string? Badge { get; set; }

    /// <summary>The app runs as administrator: UIPI limits what Skyline Shell can do to it unless Skyline Shell is elevated too.</summary>
    public bool Elevated { get; set; }

    /// <summary>The window is on another virtual desktop (cloaked there); activating it switches to that desktop.</summary>
    public bool OtherDesktop { get; set; }

    /// <summary>Group key: AUMID or executable path, lower case.</summary>
    public string Key => (Aumid ?? ExePath ?? "pid:" + ProcessId).ToLowerInvariant();
}

/// <summary>
/// Tracks the windows a taskbar would show. Event driven: the shell hook (created, destroyed, activated, flashing,
/// title redraw, replaced) plus WinEvents for cloak changes (UWP apps, virtual desktops). Structural changes
/// re-enumerate once per burst; per-window identity is cached.
/// </summary>
internal sealed partial class TaskWindowService : IDisposable
{
    private const int HSHELL_WINDOWCREATED = 1, HSHELL_WINDOWDESTROYED = 2, HSHELL_WINDOWACTIVATED = 4, HSHELL_REDRAW = 6;
    private const int HSHELL_WINDOWREPLACED = 13, HSHELL_MONITORCHANGED = 16, HSHELL_HIGHBIT = 0x8000;
    private const int HSHELL_FLASH = HSHELL_REDRAW | HSHELL_HIGHBIT, HSHELL_RUDEAPPACTIVATED = HSHELL_WINDOWACTIVATED | HSHELL_HIGHBIT;
    private const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<IntPtr, TaskWindow> _windows = [];
    private readonly DispatcherTimer _refresh;
    private readonly WinEventProc _cloakProc;
    private readonly StringBuilder _buffer = new(512);
    private HwndSource? _source;
    private uint _shellMessage;
    private IntPtr _cloakHook;

    public TaskWindowService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _cloakProc = OnCloak;
        _refresh = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(60) };
        _refresh.Tick += (_, _) =>
        {
            _refresh.Stop();
            Refresh();
        };
    }

    /// <summary>Windows in the order they were first seen.</summary>
    public IReadOnlyCollection<TaskWindow> Windows => _windows.Values;

    /// <summary>
    /// The active window, ignoring Skyline Shell's own panels, menus and previews (Preferences counts as an app): what the user
    /// was working in when they clicked the dock.
    /// </summary>
    public IntPtr ActiveWindow { get; private set; }

    private static bool IsOwnPanel(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == App.PreferencesHandle) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>The foreground window now, or the last app window when Skyline Shell's own panel is in front.</summary>
    public IntPtr ExternalForeground()
    {
        IntPtr foreground = GetForegroundWindow();
        return IsOwnPanel(foreground) ? ActiveWindow : foreground;
    }

    /// <summary>The set of windows changed.</summary>
    public event Action? Changed;

    /// <summary>A window's title, badge, attention or active state changed.</summary>
    public event Action<TaskWindow?>? Updated;

    public bool IsRunning => _source != null;

    public void Start()
    {
        if (_source != null) return;
        _source = new HwndSource(new HwndSourceParameters("SkylineShellShellHook")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x00000080,
        });
        _source.AddHook(WndProc);
        _shellMessage = RegisterWindowMessage("SHELLHOOK");
        if (!RegisterShellHookWindow(_source.Handle)) Log.Info("Dock: RegisterShellHookWindow failed");
        _cloakHook = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _cloakProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        ActiveWindow = IsOwnPanel(GetForegroundWindow()) ? IntPtr.Zero : GetForegroundWindow();
        Refresh();
    }

    public void Stop()
    {
        if (_source is null) return;
        DeregisterShellHookWindow(_source.Handle);
        if (_cloakHook != IntPtr.Zero) UnhookWinEvent(_cloakHook);
        _cloakHook = IntPtr.Zero;
        _source.Dispose();
        _source = null;
        _refresh.Stop();
        _windows.Clear();
    }

    public void Dispose() => Stop();

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != _shellMessage || _shellMessage == 0) return IntPtr.Zero;
        try
        {
            OnShellEvent((int)wParam.ToInt64(), lParam);
        }
        catch (Exception ex)
        {
            Log.Error("Dock: shell hook event failed", ex);
        }
        return IntPtr.Zero;
    }

    /// <summary>Windows the dock just tried to activate: window → (end of suppression, hard limit).</summary>
    private static readonly Dictionary<IntPtr, (long Until, long Limit)> Suppressed = [];

    /// <summary>
    /// The dock is about to activate this window. When Windows refuses (a foreground lock) it flashes the window
    /// instead, about once a second until it is focused; those flashes are not a request from the app. They are ignored
    /// while they keep coming (each one extends the window by 2.5 s, at most 60 s) or until the window gets the focus.
    /// </summary>
    public static void SuppressAttention(IntPtr hwnd)
    {
        long now = Environment.TickCount64;
        Suppressed[hwnd] = (now + 2500, now + 60000);
    }

    private static bool IsAttentionSuppressed(IntPtr hwnd)
    {
        if (!Suppressed.TryGetValue(hwnd, out var entry)) return false;
        long now = Environment.TickCount64;
        if (now > entry.Until || now > entry.Limit)
        {
            Suppressed.Remove(hwnd);
            return false;
        }
        Suppressed[hwnd] = (Math.Min(now + 2500, entry.Limit), entry.Limit);
        return true;
    }

    private readonly Dictionary<int, int> _eventCounts = [];
    private DateTime _countSince = DateTime.UtcNow;

    private void OnShellEvent(int code, IntPtr window)
    {
        if (Log.TraceEnabled)
        {
            _eventCounts[code] = _eventCounts.GetValueOrDefault(code) + 1;
            if (DateTime.UtcNow - _countSince >= TimeSpan.FromSeconds(30))
            {
                Log.Trace("Dock shell events in 30 s: " + string.Join(", ", _eventCounts.Select(c => $"0x{c.Key:X}={c.Value}")));
                _eventCounts.Clear();
                _countSince = DateTime.UtcNow;
            }
        }
        switch (code)
        {
            case HSHELL_WINDOWCREATED or HSHELL_WINDOWDESTROYED or HSHELL_WINDOWREPLACED or HSHELL_MONITORCHANGED:
                ScheduleRefresh();
                break;
            case HSHELL_WINDOWACTIVATED or HSHELL_RUDEAPPACTIVATED:
                if (IsOwnPanel(window)) break; // a dock menu or preview: the app below stays the active one
                Suppressed.Remove(window); // it got the focus: later flashes are the app's own again
                ActiveWindow = window;
                Log.Trace($"Dock: activated 0x{window:X} ({(_windows.TryGetValue(window, out var a) ? a.ExePath : "untracked")})");
                if (_windows.TryGetValue(window, out var active) && active.Attention) active.Attention = false;
                if (window != IntPtr.Zero && !_windows.ContainsKey(window)) ScheduleRefresh();
                Updated?.Invoke(null);
                break;
            case HSHELL_FLASH:
                if (IsAttentionSuppressed(window))
                {
                    Log.Trace($"Dock: flash of 0x{window:X} ignored (caused by a dock activation, not the app)");
                    break;
                }
                if (_windows.TryGetValue(window, out var flashing) && window != GetForegroundWindow())
                {
                    flashing.Attention = true;
                    Log.Trace($"Dock: attention requested by {flashing.ExePath}");
                    Updated?.Invoke(flashing);
                }
                break;
            case HSHELL_REDRAW:
                if (_windows.TryGetValue(window, out var redrawn))
                {
                    string title = TitleOf(window);
                    if (title != redrawn.Title)
                    {
                        // Titles change often (terminal spinners, progress); only a badge change concerns the dock.
                        redrawn.Title = title;
                        string? badge = BadgeOf(title);
                        if (badge != redrawn.Badge)
                        {
                            redrawn.Badge = badge;
                            Log.Trace($"Dock: badge '{badge}' for {redrawn.ExePath}");
                            Updated?.Invoke(redrawn);
                        }
                    }
                }
                else ScheduleRefresh();
                break;
        }
    }

    private void OnCloak(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;
        _desktopCache.Remove(hwnd); // switching desktops cloaks and uncloaks windows
        ScheduleRefresh();
    }

    private readonly Dictionary<IntPtr, bool> _desktopCache = [];

    /// <summary>Cloaked window: true when it is on another virtual desktop (cached per window until its cloak changes).</summary>
    private bool IsOnOtherDesktop(IntPtr hwnd)
    {
        if (_desktopCache.TryGetValue(hwnd, out bool other)) return other;
        other = VirtualDesktops.IsOnOtherDesktop(hwnd);
        _desktopCache[hwnd] = other;
        return other;
    }

    private void ScheduleRefresh()
    {
        if (!_refresh.IsEnabled) _refresh.Start();
    }

    /// <summary>Re-enumerates top-level windows; identity is resolved once per window.</summary>
    public void Refresh()
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        var seen = new HashSet<IntPtr>();
        bool changed = false;
        uint own = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!AppWindows.IsEligible(hwnd, own, _buffer, out uint pid, out bool cloaked)) return true;
            if (cloaked && !IsOnOtherDesktop(hwnd)) return true; // a hidden UWP frame, not a window on another desktop
            seen.Add(hwnd);
            if (_windows.TryGetValue(hwnd, out var known))
            {
                if (known.OtherDesktop != cloaked)
                {
                    known.OtherDesktop = cloaked;
                    changed = true;
                }
                if (known.Unresolved && Resolve(known, pid)) changed = true;
                return true;
            }
            var window = new TaskWindow { Hwnd = hwnd, OtherDesktop = cloaked };
            Resolve(window, pid);
            window.Title = TitleOf(hwnd);
            window.Badge = BadgeOf(window.Title);
            _windows[hwnd] = window;
            changed = true;
            return true;
        }, IntPtr.Zero);
        foreach (var gone in _windows.Keys.Where(h => !seen.Contains(h)).ToList())
        {
            _windows.Remove(gone);
            changed = true;
        }
        foreach (var stale in _desktopCache.Keys.Where(h => !IsWindow(h)).ToList()) _desktopCache.Remove(stale);
        if (changed) Changed?.Invoke();
        if (Log.TraceEnabled)
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms > 8) Log.Trace($"Dock: window refresh took {ms:0} ms ({_windows.Count} windows, changed={changed})");
        }
    }

    /// <summary>Fills process, path and AUMID. Returns true when a pending UWP frame got its real app.</summary>
    private bool Resolve(TaskWindow window, uint pid)
    {
        _buffer.Clear();
        GetClassName(window.Hwnd, _buffer, _buffer.Capacity);
        bool frame = _buffer.ToString() == "ApplicationFrameWindow";
        if (frame)
        {
            uint appPid = ActiveWindowService.ResolveFramePid(window.Hwnd, pid);
            bool wasUnresolved = window.Unresolved;
            window.Unresolved = appPid == pid;
            pid = appPid;
            if (wasUnresolved && window.Unresolved) return false;
        }
        window.ProcessId = pid;
        window.ExePath = WindowActions.GetProcessPath(pid);
        window.Elevated = WindowActions.IsElevated(pid);
        window.Aumid = AppIdentity.WindowAumid(window.Hwnd) ?? WindowActions.GetPackagedAppId(pid);
        if (window.Aumid is null && window.ExePath != null && window.ExePath.Equals(AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase))
            window.Aumid = AppIdentity.ExplorerAumid;
        return frame && !window.Unresolved;
    }

    private string TitleOf(IntPtr hwnd)
    {
        _buffer.Clear();
        GetWindowText(hwnd, _buffer, _buffer.Capacity);
        return _buffer.ToString();
    }

    /// <summary>Unread counts that apps put in their title ("Telegram (3)", "(12) Inbox", "Slack - 4 new"…) .</summary>
    internal static string? BadgeOf(string title)
    {
        string clean = title.Trim('‎', '‏', ' ');
        var match = BadgePattern().Match(clean);
        if (!match.Success) return null;
        string value = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return int.TryParse(value, out int n) && n > 0 ? (n > 99 ? "99+" : n.ToString()) : null;
    }

    [GeneratedRegex(@"^\((\d{1,5})\)\s|\s\((\d{1,5})\)$")]
    private static partial Regex BadgePattern();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterShellHookWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DeregisterShellHookWindow(IntPtr hwnd);
}
