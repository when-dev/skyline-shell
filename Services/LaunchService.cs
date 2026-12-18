using System.IO;
using System.Text;
using Microsoft.Win32;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Quick-launch items (the menu bar) and the foreground technique shared with the dock. Window matching is
/// <see cref="AppMatcher"/>, the click logic <see cref="DockActivation"/>, both shared with the dock.
/// </summary>
internal static class LaunchService
{
    /// <summary>Set by the self-test: never simulate the Alt key to win the foreground.</summary>
    public static bool NoKeyboardFallback { get; set; }

    /// <summary>The click state machine shared with the dock (debounce, launch, restore, focus, Start menu, hints).</summary>
    private static readonly DockActivation Activation = CreateActivation();

    private static DockActivation CreateActivation()
    {
        var activation = new DockActivation();
        activation.Refused += (_, hint) => Views.Toast.Show(hint, 6000);
        return activation;
    }

    /// <summary>
    /// A quick-launch click, through the same state machine and window matching as the dock: not running → launch;
    /// running without a window → start again (single-instance apps show their window); minimized → restore;
    /// behind other windows, on another monitor or desktop → bring forward; already in front → nothing (minimizing is
    /// the dock's job); several windows → the most recently used one. Shift or middle click: a new window.
    /// </summary>
    public static DockClickResult? Launch(LauncherItem item, bool forceNew)
    {
        var matcher = AppMatcher.For(item.Command);
        if (item.AlwaysNew && !matcher.IsDocument)
        {
            // The app's own "new window" switch (wt -w -1, --new-window, a new Explorer window), so Terminal never
            // turns this into a tab of an existing window.
            Start(item, matcher, newWindow: true);
            return null;
        }
        if (matcher.IsDocument || !item.FocusExisting)
        {
            Log.Trace($"Launch '{item.Name}': opening {item.Command}");
            SystemActions.Open(item.Command, item.Arguments);
            return null;
        }
        var app = new ViewModels.DockItem
        {
            Kind = ViewModels.DockItemKind.App,
            Key = "launcher:" + item.Name.ToLowerInvariant(),
            Name = item.Name,
            Pin = new DockPin { Name = item.Name, Path = item.Command, Arguments = item.Arguments, ExePath = matcher.ExePath, Aumid = matcher.Aumid },
        };
        app.Windows.AddRange(matcher.FindWindows());
        var result = Activation.Click(app, ExternalForeground(), forceNew, (_, newWindow) => Start(item, matcher, newWindow), quickLaunch: true);
        Log.Trace($"Launch '{item.Name}': {app.Windows.Count} window(s), {result.State} -> {result.Action}");
        if (result.Hung != null) Views.Toast.Show($"{item.Name} is not responding.", 4000);
        LastResult = result;
        return result;
    }

    /// <summary>The last quick-launch decision (the self-test reads it).</summary>
    internal static DockClickResult? LastResult { get; private set; }

    private static void Start(LauncherItem item, AppMatcher matcher, bool newWindow)
    {
        string target = item.Command;
        string? arguments = item.Arguments;
        if (newWindow)
        {
            var (newTarget, newArguments) = AppMatcher.NewWindow(matcher.ExeNames.FirstOrDefault() ?? "", matcher.ExePath ?? target, arguments);
            target = newTarget ?? target;
            arguments = newArguments;
        }
        Log.Trace($"Launch '{item.Name}': starting {target} {arguments}");
        SystemActions.Open(target, arguments);
    }

    /// <summary>The foreground window, unless it is one of Skyline Shell's own panels or menus (then none).</summary>
    private static IntPtr ExternalForeground()
    {
        IntPtr foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out uint pid);
        return pid == (uint)Environment.ProcessId && foreground != App.PreferencesHandle ? IntPtr.Zero : foreground;
    }

    /// <summary>
    /// Restores and activates a window despite the foreground lock: plain SetForegroundWindow (allowed because
    /// Skyline Shell just received the click), then AttachThreadInput to the current foreground thread, then the
    /// simulated-Alt technique.
    /// </summary>
    public static void ForceForeground(IntPtr hwnd) => ForceForeground(hwnd, allowKeyboard: true);

    /// <param name="allowKeyboard">False: never simulate the Alt key (retries use only the input-free techniques).</param>
    public static void ForceForeground(IntPtr hwnd, bool allowKeyboard)
    {
        if (IsIconic(hwnd)) WindowActions.Restore(hwnd);
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;

        // Never attach to a hung foreground thread: our own input queue would then wait for it.
        IntPtr foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && WindowActions.IsHung(foreground))
        {
            Log.Trace("Foreground window is not responding; not attaching to it");
            return;
        }
        uint target = GetWindowThreadProcessId(foreground, out _);
        uint self = GetCurrentThreadId();
        if (target != 0 && target != self && AttachThreadInput(self, target, true))
        {
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                AttachThreadInput(self, target, false);
            }
        }
        if (GetForegroundWindow() == hwnd) return;

        if (NoKeyboardFallback || !allowKeyboard)
        {
            Log.Trace($"Foreground refused (no keyboard fallback): {(GetForegroundWindow() == hwnd ? "ok" : "refused")}");
            return;
        }
        const byte VK_MENU = 0x12;
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
        Log.Trace($"Foreground after fallbacks: {(GetForegroundWindow() == hwnd ? "ok" : "refused")}");
    }
}
