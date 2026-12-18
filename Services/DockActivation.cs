using System.Diagnostics;
using System.IO;
using System.Text;
using SkylineShell.ViewModels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>What the app behind a dock tile looks like at the moment of the click.</summary>
internal enum DockClickState
{
    /// <summary>No process and no window: launch it.</summary>
    NotRunning,

    /// <summary>The process runs but has no taskbar window (a tray-only app): make a window appear.</summary>
    RunningNoWindow,

    /// <summary>One window, minimized: restore and focus it.</summary>
    OneMinimized,

    /// <summary>One window, visible but not in front (also on another monitor or virtual desktop): bring it forward.</summary>
    OneUnfocused,

    /// <summary>One window and it is the active one: minimize it (or do nothing, per Preferences).</summary>
    OneFocused,

    /// <summary>Several windows: offer the window picker.</summary>
    Several,
}

internal enum DockClickAction
{
    Launch,
    NewWindow,
    LaunchSuppressed,
    ShowWindow,
    Restore,
    Focus,
    Minimize,
    Nothing,
    Picker,
    Debounced,
}

/// <summary>The decision for one click, for the view (picker, hint) and for the self-test.</summary>
internal sealed record DockClickResult(DockClickState State, DockClickAction Action, IReadOnlyList<TaskWindow>? Windows = null, string? Hint = null)
{
    /// <summary>The target window does not respond: the view offers Force Quit.</summary>
    public TaskWindow? Hung { get; init; }
}

/// <summary>
/// The dock's click logic as one state machine. A click is first classified (<see cref="DockClickState"/>) from the
/// windows the dock tracks and the window that was in front when the button went down, then exactly one action runs:
/// <code>
/// rapid second click on the same tile (&lt; 250 ms)       → ignored (Debounced)
/// Shift or middle click                                → new window / new instance (NewWindow)
/// NotRunning                                           → Launch; again within 1.5 s → ignored (LaunchSuppressed)
/// RunningNoWindow (tray-only app)                      → start it again (single-instance apps show their window);
///                                                        if no window appears within 2.5 s, show its hidden main window
/// OneMinimized                                         → Restore and focus
/// OneUnfocused (other monitor / virtual desktop too)   → Focus (activating switches to the window's desktop)
/// OneFocused                                           → Minimize, or Nothing when Preferences say "Do nothing" or the
///                                                        window is full screen (games and videos are left alone)
/// Several                                              → Picker
/// </code>
/// Rules that apply in every state:
/// <list type="bullet">
/// <item>"Focused" means the window, or one of its owned windows (a modal dialog), is in front. Skyline Shell's own menus and
/// previews never count; the dock never takes the focus (WS_EX_NOACTIVATE), and the foreground window is read when the
/// mouse button goes down.</item>
/// <item>Focusing a window with an open modal dialog activates the dialog (its last active popup).</item>
/// <item>A window that does not respond (IsHungAppWindow) never blocks the dock: only non-blocking calls are made and
/// the view offers Force Quit.</item>
/// <item>Elevated apps (Task Manager): UIPI blocks ShowWindow, so minimize and restore are posted as WM_SYSCOMMAND,
/// which UIPI lets through; if Windows still refuses, the view shows a hint instead of silently doing nothing.</item>
/// <item>Tool windows, cloaked UWP frames and Skyline Shell's panels are never dock windows (TaskWindowService).</item>
/// </list>
/// </summary>
internal sealed class DockActivation
{
    public static readonly TimeSpan ClickDebounce = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan LaunchDebounce = TimeSpan.FromMilliseconds(1500);

    private readonly Dictionary<string, long> _lastClick = [];
    private readonly Dictionary<string, long> _lastLaunch = [];

    /// <summary>Classifies the click without doing anything.</summary>
    public static DockClickState Classify(DockItem item, IntPtr foreground)
    {
        var windows = item.Windows;
        if (windows.Count == 0) return FindProcess(item) != null ? DockClickState.RunningNoWindow : DockClickState.NotRunning;
        if (windows.Count > 1) return DockClickState.Several;
        var window = windows[0];
        if (IsIconic(window.Hwnd)) return DockClickState.OneMinimized;
        return !window.OtherDesktop && WindowActions.IsSameTopLevel(foreground, window.Hwnd) ? DockClickState.OneFocused : DockClickState.OneUnfocused;
    }

    /// <summary>
    /// Handles a click on an app tile. <paramref name="foreground"/> is the app window that was in front when the button
    /// went down; <paramref name="newWindow"/> is Shift or the middle button.
    /// </summary>
    /// <param name="quickLaunch">
    /// The menu bar's quick launch: an app already in front is left alone (minimizing is the dock's job), and with
    /// several windows the most recently used one comes forward instead of the picker.
    /// </param>
    public DockClickResult Click(DockItem item, IntPtr foreground, bool newWindow, Action<DockItem, bool> launch, bool quickLaunch = false)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastClick.TryGetValue(item.Key, out long last) && Stopwatch.GetElapsedTime(last, now) < ClickDebounce)
        {
            Log.Trace($"Dock: second click on {item.Name} within {ClickDebounce.TotalMilliseconds:0} ms ignored");
            return new DockClickResult(Classify(item, foreground), DockClickAction.Debounced);
        }
        _lastClick[item.Key] = now;

        // Start, Search and the shell's flyouts block every activation while they are open: close them first.
        ShellFlyouts.DismissIfOpen();

        var state = Classify(item, foreground);
        if (newWindow)
        {
            launch(item, item.Windows.Count > 0);
            return new DockClickResult(state, DockClickAction.NewWindow);
        }
        Log.Trace($"Dock: click on {item.Name}: {state}");
        switch (state)
        {
            case DockClickState.NotRunning:
            case DockClickState.RunningNoWindow:
                if (_lastLaunch.TryGetValue(item.Key, out long launched) && Stopwatch.GetElapsedTime(launched) < LaunchDebounce)
                {
                    Log.Trace($"Dock: {item.Name} is already starting; click ignored");
                    return new DockClickResult(state, DockClickAction.LaunchSuppressed);
                }
                _lastLaunch[item.Key] = Stopwatch.GetTimestamp();
                launch(item, false);
                if (state == DockClickState.RunningNoWindow)
                {
                    ShowHiddenWindowLater(item);
                    return new DockClickResult(state, DockClickAction.ShowWindow);
                }
                return new DockClickResult(state, DockClickAction.Launch);

            case DockClickState.Several when quickLaunch:
                // The windows come in Z order: the first is the most recently used.
                Focus(item.Windows[0]);
                return new DockClickResult(state, DockClickAction.Focus, Hint: CheckFocusLater(item, item.Windows[0]));
            case DockClickState.Several:
                return new DockClickResult(state, DockClickAction.Picker, item.Windows.ToList());
        }

        var window = item.Windows[0];
        if (WindowActions.IsHung(window.Hwnd))
        {
            // Only non-blocking calls on a hung window; the view offers Force Quit.
            Log.Info($"Dock: {item.Name} is not responding");
            if (state == DockClickState.OneMinimized) WindowActions.Restore(window.Hwnd);
            else SetForegroundWindow(window.Hwnd);
            return new DockClickResult(state, DockClickAction.Nothing, Hint: $"{item.Name} is not responding.") { Hung = window };
        }

        switch (state)
        {
            case DockClickState.OneFocused when quickLaunch:
                return new DockClickResult(state, DockClickAction.Nothing);
            case DockClickState.OneFocused:
                if (App.Settings.Current.DockClickActive == "Nothing")
                    return new DockClickResult(state, DockClickAction.Nothing);
                if (WindowActions.IsFullScreen(window.Hwnd))
                {
                    Log.Trace($"Dock: {item.Name} is full screen; not minimizing it");
                    return new DockClickResult(state, DockClickAction.Nothing);
                }
                WindowActions.Minimize(window.Hwnd);
                return new DockClickResult(state, DockClickAction.Minimize, Hint: CheckLater(item, window, minimized: true));

            case DockClickState.OneMinimized:
                Focus(window);
                return new DockClickResult(state, DockClickAction.Restore, Hint: CheckLater(item, window, minimized: false));

            default: // OneUnfocused
                Focus(window);
                return new DockClickResult(state, DockClickAction.Focus, Hint: CheckFocusLater(item, window));
        }
    }

    /// <summary>
    /// True when this tile launched its app within the last 5 s: a window that then flashes was refused the foreground
    /// after our launch (for example while Start was closing), not asking for attention by itself.
    /// </summary>
    public bool LaunchedRecently(DockItem item) =>
        _lastLaunch.TryGetValue(item.Key, out long launched) && Stopwatch.GetElapsedTime(launched) < TimeSpan.FromSeconds(5);

    /// <summary>Raised when an action on an elevated window did not take effect (the view shows the hint).</summary>
    public event Action<DockItem, string>? Refused;

    /// <summary>
    /// For elevated windows, checks 400 ms later whether Windows let the action through; returns the immediate hint
    /// (none) and raises <see cref="Refused"/> if needed.
    /// </summary>
    private string? CheckLater(DockItem item, TaskWindow window, bool minimized)
    {
        if (!window.Elevated || WindowActions.IsSelfElevated) return null;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsWindow(window.Hwnd) || IsIconic(window.Hwnd) == minimized) return;
            Log.Info($"Dock: Windows refused to {(minimized ? "minimize" : "restore")} the elevated {item.Name}");
            Refused?.Invoke(item, $"{item.Name} runs as administrator, and Windows did not let Skyline Shell {(minimized ? "minimize" : "restore")} it. " +
                                  "Turn on \"Run Skyline Shell as administrator\" in Preferences > General to control elevated apps.");
        };
        timer.Start();
        return null;
    }

    /// <summary>
    /// Elevated windows: if the window is still not in front 600 ms after the click (Windows refused), raise
    /// <see cref="Refused"/> with a hint instead of doing nothing silently.
    /// </summary>
    private string? CheckFocusLater(DockItem item, TaskWindow window)
    {
        if (!window.Elevated || WindowActions.IsSelfElevated) return null;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsWindow(window.Hwnd) || WindowActions.IsSameTopLevel(GetForegroundWindow(), window.Hwnd)) return;
            Log.Info($"Activation: Windows refused to bring the elevated {item.Name} forward");
            Refused?.Invoke(item, $"{item.Name} runs as administrator, and Windows did not let Skyline Shell bring it forward. " +
                                  "Turn on \"Run Skyline Shell as administrator\" in Preferences > General to control elevated apps.");
        };
        timer.Start();
        return null;
    }

    /// <summary>Restores if needed and activates the window, or its open modal dialog.</summary>
    public static void Focus(TaskWindow window)
    {
        IntPtr target = WindowActions.ActivationTarget(window.Hwnd);
        Log.Trace($"Dock: focusing {window.ExePath} 0x{window.Hwnd:X}{(target != window.Hwnd ? $" (its dialog 0x{target:X})" : "")}");
        // If Windows still refuses the activation it flashes the window instead; that is our doing, not the app asking
        // for attention, so it must not bounce.
        TaskWindowService.SuppressAttention(window.Hwnd);
        if (target != window.Hwnd) TaskWindowService.SuppressAttention(target);
        if (IsIconic(window.Hwnd)) WindowActions.Restore(window.Hwnd);
        LaunchService.ForceForeground(target);
        if (!WindowActions.IsSameTopLevel(GetForegroundWindow(), window.Hwnd)) RetryFocus(window.Hwnd, target);
    }

    /// <summary>
    /// Right after Start or a flyout closes (or while a restore animation runs) Windows may still refuse the activation
    /// for a moment. Try again up to 4 times, 120 ms apart, without keystrokes; stop as soon as the window is in front.
    /// </summary>
    private static void RetryFocus(IntPtr hwnd, IntPtr target)
    {
        int attempts = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            if (!IsWindow(hwnd) || WindowActions.IsSameTopLevel(GetForegroundWindow(), hwnd) || ++attempts > 4)
            {
                timer.Stop();
                Log.Trace($"Dock: focus retries for 0x{hwnd:X}: {(WindowActions.IsSameTopLevel(GetForegroundWindow(), hwnd) ? "in front" : "still refused")} after {attempts}");
                return;
            }
            ShellFlyouts.DismissIfOpen();
            TaskWindowService.SuppressAttention(hwnd);
            LaunchService.ForceForeground(target, allowKeyboard: false);
        };
        timer.Start();
    }

    /// <summary>
    /// Tray-only apps: after starting the app again, if it still shows no window 2.5 s later, show its hidden main
    /// window directly.
    /// </summary>
    private static void ShowHiddenWindowLater(DockItem item)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (item.Windows.Count > 0) return;
            if (item.Pin?.ExePath is { } exe && exe.Equals(AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase)) return; // the shell
            var pids = FindProcess(item);
            if (pids is null) return;
            IntPtr hidden = HiddenMainWindow(pids);
            if (hidden == IntPtr.Zero)
            {
                Log.Info($"Dock: {item.Name} runs without a window and did not open one");
                return;
            }
            Log.Info($"Dock: showing the hidden window of {item.Name} (0x{hidden:X})");
            TaskWindowService.SuppressAttention(hidden);
            ShowWindowAsync(hidden, 5 /* SW_SHOW */);
            if (IsIconic(hidden)) WindowActions.Restore(hidden);
            LaunchService.ForceForeground(hidden);
        };
        timer.Start();
    }

    /// <summary>Process ids running the tile's app (by AUMID for Store apps, else by executable path), or null.</summary>
    internal static HashSet<uint>? FindProcess(DockItem item)
    {
        string? exe = item.Pin?.ExePath ?? (item.LaunchPath is { } l && l.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? l : null);
        string? aumid = item.Pin?.Aumid;
        if (exe is null && aumid is null) return null;
        var result = new HashSet<uint>();
        string? name = exe != null ? Path.GetFileNameWithoutExtension(exe) : null;
        foreach (var process in name != null ? Process.GetProcessesByName(name) : Process.GetProcesses())
        {
            using (process)
            {
                uint pid = (uint)process.Id;
                if (pid == Environment.ProcessId) continue;
                if (exe != null && WindowActions.GetProcessPath(pid) is { } path && path.Equals(exe, StringComparison.OrdinalIgnoreCase))
                    result.Add(pid);
                else if (exe is null && aumid != null && WindowActions.GetPackagedAppId(pid) is { } id && id.Equals(aumid, StringComparison.OrdinalIgnoreCase))
                    result.Add(pid);
            }
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>A hidden, captioned, unowned top-level window of one of the processes (a main window hidden to the tray).</summary>
    private static IntPtr HiddenMainWindow(HashSet<uint> pids)
    {
        IntPtr found = IntPtr.Zero;
        var buffer = new StringBuilder(256);
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero || GetWindowTextLength(hwnd) == 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pids.Contains(pid)) return true;
            const long WS_CAPTION = 0x00C00000, WS_EX_TOOLWINDOW = 0x80;
            if ((GetWindowLongPtr(hwnd, -16).ToInt64() & WS_CAPTION) != WS_CAPTION) return true;
            if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return true;
            buffer.Clear();
            GetClassName(hwnd, buffer, buffer.Capacity);
            if (buffer.ToString() is "IME" or "MSCTFIME UI" or "tooltips_class32") return true;
            if (!GetWindowRect(hwnd, out var rect) || rect.Right - rect.Left < 200 || rect.Bottom - rect.Top < 150) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
