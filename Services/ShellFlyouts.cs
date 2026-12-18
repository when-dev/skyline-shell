using System.Diagnostics;
using System.Text;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// The Start menu, Search and the shell's flyouts (Quick Settings, notifications, calendar, tray overflow) hold the
/// foreground so tightly that Windows refuses every other activation while they are open: SetForegroundWindow,
/// AttachThreadInput and the Alt trick all fail, and Windows flashes the app instead. A dock click therefore closes them
/// first, without keystrokes: WM_SYSCOMMAND SC_TASKLIST posted to explorer's taskbar toggles Start (it closes Start,
/// and Search, which shares Start's host). Any other flyout loses its light-dismiss focus when Start opens, so it is
/// opened and closed again.
/// </summary>
internal static class ShellFlyouts
{
    private static readonly HashSet<string> StartHosts = new(StringComparer.OrdinalIgnoreCase) { "SearchHost", "StartMenuExperienceHost", "SearchApp" };
    private static readonly HashSet<string> FlyoutHosts = new(StringComparer.OrdinalIgnoreCase) { "ShellExperienceHost", "ShellHost" };
    private static readonly HashSet<string> ExplorerFlyoutClasses = new(StringComparer.Ordinal)
    {
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow", "Windows.UI.Core.CoreWindow",
    };

    /// <summary>What is in front: "Start" (Start or Search), "Flyout" (another shell flyout) or null (an ordinary window).</summary>
    public static string? OpenFlyout()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return null;
        GetWindowThreadProcessId(foreground, out uint pid);
        string name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch
        {
            return null;
        }
        if (StartHosts.Contains(name)) return "Start";
        if (FlyoutHosts.Contains(name)) return "Flyout";
        if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            var buffer = new StringBuilder(128);
            GetClassName(foreground, buffer, buffer.Capacity);
            if (ExplorerFlyoutClasses.Contains(buffer.ToString())) return "Flyout";
        }
        return null;
    }

    /// <summary>Closes Start, Search or a shell flyout if one is in front; waits (at most 500 ms) until it has let go.</summary>
    public static bool DismissIfOpen()
    {
        string? open = OpenFlyout();
        if (open is null) return false;
        IntPtr tray = ExplorerTray();
        if (tray == IntPtr.Zero) return false;
        Log.Info($"Dock: {(open == "Start" ? "Start or Search" : "a shell flyout")} is open; closing it before activating the app");
        PostMessage(tray, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF130) /* SC_TASKLIST */, IntPtr.Zero);
        if (WaitUntilClosed(250)) return true;
        if (open == "Flyout" && OpenFlyout() == "Start")
        {
            // The first toggle opened Start over the flyout (which closed); the second closes Start.
            PostMessage(tray, 0x0112, new IntPtr(0xF130), IntPtr.Zero);
            if (WaitUntilClosed(250)) return true;
        }
        Log.Info("Dock: the shell flyout did not close");
        return false;
    }

    private static bool WaitUntilClosed(int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            if (OpenFlyout() is null) return true;
            Thread.Sleep(15);
        }
        return OpenFlyout() is null;
    }

    /// <summary>Explorer's own Shell_TrayWnd (Skyline Shell has one too while it hosts the tray).</summary>
    private static IntPtr ExplorerTray()
    {
        IntPtr tray = IntPtr.Zero;
        uint own = (uint)Environment.ProcessId;
        while ((tray = Tray.FindWindowEx(IntPtr.Zero, tray, "Shell_TrayWnd", null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(tray, out uint pid);
            if (pid != own) return tray;
        }
        return IntPtr.Zero;
    }
}
