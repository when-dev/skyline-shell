using System.Text;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

internal sealed record AppWindow(IntPtr Hwnd, uint ProcessId, string Key, string Title);

/// <summary>
/// Taskbar-style app windows, enumerated on demand (for Hide / Hide Others / Quit).
/// Nothing is tracked in the background.
/// </summary>
internal static class AppWindows
{
    private static readonly HashSet<string> SkippedClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "Shell_InputSwitchTopLevelWindow", "TopLevelWindowForOverflowXamlIsland",
        "Xaml_WindowedPopupClass", "ForegroundStaging", "MultitaskingViewFrame", "NotifyIconOverflowWindow",
    };

    public static List<AppWindow> Enumerate()
    {
        var result = new List<AppWindow>();
        var buffer = new StringBuilder(512);
        uint own = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (IsEligible(hwnd, own, buffer, out uint pid))
            {
                buffer.Clear();
                GetClassName(hwnd, buffer, buffer.Capacity);
                if (buffer.ToString() == "ApplicationFrameWindow") pid = ActiveWindowService.ResolveFramePid(hwnd, pid);
                string key = (WindowActions.GetPackagedAppId(pid) ?? WindowActions.GetProcessPath(pid) ?? "pid:" + pid).ToLowerInvariant();
                buffer.Clear();
                GetWindowText(hwnd, buffer, buffer.Capacity);
                result.Add(new AppWindow(hwnd, pid, key, buffer.ToString()));
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Key (packaged app id or exe path, lower case) used to group windows of one app.</summary>
    public static string KeyFor(uint pid) =>
        (WindowActions.GetPackagedAppId(pid) ?? WindowActions.GetProcessPath(pid) ?? "pid:" + pid).ToLowerInvariant();

    internal static bool IsEligible(IntPtr hwnd, uint own, StringBuilder buffer, out uint pid) =>
        IsEligible(hwnd, own, buffer, out pid, out bool cloaked) && !cloaked;

    /// <summary>
    /// A window a taskbar would show. Skyline Shell's own windows are skipped except Preferences (a normal app window, also in
    /// the dock and Alt+Tab). Cloaked windows pass with <paramref name="cloaked"/> set: they are hidden UWP frames, or
    /// windows on another virtual desktop, which the caller tells apart.
    /// </summary>
    internal static bool IsEligible(IntPtr hwnd, uint own, StringBuilder buffer, out uint pid, out bool cloaked)
    {
        pid = 0;
        cloaked = false;
        if (!IsWindowVisible(hwnd) || GetAncestor(hwnd, GA_ROOT) != hwnd) return false;
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_APPWINDOW) == 0)
        {
            if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return false;
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;
        }
        if (GetWindowTextLength(hwnd) == 0) return false;
        cloaked = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloak, sizeof(int)) == 0 && cloak != 0;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0 || (pid == own && hwnd != App.PreferencesHandle)) return false;
        buffer.Clear();
        GetClassName(hwnd, buffer, buffer.Capacity);
        return !SkippedClasses.Contains(buffer.ToString());
    }
}
