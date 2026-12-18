using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Hides explorer's taskbar while the Skyline Shell dock replaces it, and always gives it back.
/// <para>
/// The taskbar is switched to auto-hide (so it no longer reserves the bottom of the screen) and its windows are hidden
/// (so it never slides in). Start, search, the flyouts and the Win+ hotkeys keep working because explorer still owns
/// them. Before anything changes the original state is written to taskbar-state.json; the file exists exactly while the
/// taskbar is hidden, so every exit path (quit, crash via the watchdog, <c>SkylineShell.exe --restore-taskbar</c>) can restore it.
/// </para>
/// </summary>
internal sealed class TaskbarService : IDisposable
{
    private const uint ABM_GETSTATE = 0x04;
    private const uint ABM_SETSTATE = 0x0A;
    private const int ABS_AUTOHIDE = 0x01;
    private const int ABS_ALWAYSONTOP = 0x02;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    private static readonly string StatePath = Path.Combine(Log.Folder, "taskbar-state.json");

    private readonly Dispatcher _dispatcher;
    private readonly WinEventProc _showProc;
    private IntPtr _showHook;
    private uint _hookedPid;

    public TaskbarService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _showProc = OnShow;
    }

    public bool IsHidden { get; private set; }

    private sealed record SavedState(bool AutoHide);

    /// <summary>Hides the native taskbar (idempotent). The original state is saved first.</summary>
    public void Hide()
    {
        var trays = ExplorerTrays();
        if (trays.Count == 0)
        {
            Log.Info("Taskbar: explorer's taskbar is not up yet; will hide it when it appears");
            IsHidden = true;
            return;
        }
        if (!File.Exists(StatePath))
        {
            bool autoHide = (GetState(trays[0]) & ABS_AUTOHIDE) != 0;
            Directory.CreateDirectory(Log.Folder);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new { AutoHide = autoHide }));
            Log.Info($"Taskbar: original state saved (auto-hide {(autoHide ? "on" : "off")})");
        }
        // A crash must not leave the taskbar hidden: the watchdog restores it from the state file.
        TrayWatchdog.EnsureStarted();
        IsHidden = true;
        if ((GetState(trays[0]) & ABS_AUTOHIDE) == 0) SetState(trays[0], ABS_AUTOHIDE | ABS_ALWAYSONTOP);
        foreach (var tray in trays) ShowWindow(tray, SW_HIDE);
        HookShow(trays[0]);
        Log.Info($"Taskbar: hidden ({trays.Count} window(s))");
    }

    /// <summary>Brings the native taskbar back exactly as it was (idempotent).</summary>
    public void Restore()
    {
        Unhook();
        bool wasHidden = IsHidden;
        IsHidden = false;
        if (wasHidden || File.Exists(StatePath)) RestoreNow(AppBarService.CallScope);
    }

    /// <summary>Explorer restarted: its new taskbar windows start visible.</summary>
    public void OnTaskbarCreated()
    {
        if (!IsHidden) return;
        Unhook();
        Hide();
    }

    /// <summary>
    /// Restores the taskbar from the saved state. Without a saved state (Skyline Shell is not hiding it) the taskbar windows are
    /// only shown: the user's own auto-hide preference is left alone (the uninstaller always runs --restore-taskbar).
    /// Safe to call from any process (the --restore-taskbar switch and the watchdog use it without WPF).
    /// </summary>
    public static void RestoreNow(Action<Action>? scope = null)
    {
        if (!File.Exists(StatePath))
        {
            var visible = ExplorerTrays();
            foreach (var tray in visible) ShowWindow(tray, SW_SHOWNA);
            Log.Info($"Taskbar: no saved state; {visible.Count} taskbar window(s) shown, auto-hide setting left as is");
            return;
        }
        bool autoHide = false;
        try
        {
            if (File.Exists(StatePath))
                autoHide = JsonDocument.Parse(File.ReadAllText(StatePath)).RootElement.GetProperty("AutoHide").GetBoolean();
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar: reading the saved state failed; restoring a normal taskbar", ex);
        }
        var trays = ExplorerTrays();
        if (trays.Count > 0)
        {
            void Apply() => SetStateDirect(trays[0], autoHide ? ABS_AUTOHIDE | ABS_ALWAYSONTOP : ABS_ALWAYSONTOP);
            if (scope != null) scope(Apply);
            else Apply();
            foreach (var tray in trays) ShowWindow(tray, SW_SHOWNA);
        }
        // Explorer persists auto-hide in StuckRects3 (byte 8, bit 0) when it exits; if it was killed while hidden, the
        // saved flag would bring an auto-hide taskbar back at the next start. Put the original bit back.
        RestorePersistedAutoHide(autoHide);
        try
        {
            File.Delete(StatePath);
        }
        catch (IOException)
        {
        }
        Log.Info($"Taskbar: restored (auto-hide {(autoHide ? "on" : "off")}, {trays.Count} window(s) shown)");
    }

    private static void RestorePersistedAutoHide(bool autoHide)
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3";
        try
        {
            if (Microsoft.Win32.Registry.GetValue(key, "Settings", null) is not byte[] { Length: > 8 } settings) return;
            byte wanted = (byte)(autoHide ? settings[8] | ABS_AUTOHIDE : settings[8] & ~ABS_AUTOHIDE);
            if (settings[8] == wanted) return;
            settings[8] = wanted;
            Microsoft.Win32.Registry.SetValue(key, "Settings", settings, Microsoft.Win32.RegistryValueKind.Binary);
            Log.Info($"Taskbar: saved auto-hide flag restored to {(autoHide ? "on" : "off")}");
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar: restoring the saved auto-hide flag failed", ex);
        }
    }

    /// <summary>True while a hidden-taskbar state file exists (a previous run did not restore it).</summary>
    public static bool HasPendingRestore => File.Exists(StatePath);

    private void HookShow(IntPtr tray)
    {
        GetWindowThreadProcessId(tray, out uint pid);
        if (_showHook != IntPtr.Zero && pid == _hookedPid) return;
        Unhook();
        _hookedPid = pid;
        _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _showProc, pid, 0, WINEVENT_OUTOFCONTEXT);
    }

    private void Unhook()
    {
        if (_showHook == IntPtr.Zero) return;
        UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;
    }

    /// <summary>Explorer shows its taskbar again (Win key with auto-hide, notifications, settings changes): hide it again.</summary>
    private void OnShow(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!IsHidden || idObject != 0 || hwnd == IntPtr.Zero) return;
        if (!IsTrayClass(hwnd)) return;
        Log.Trace("Taskbar: explorer showed its taskbar; hiding it again");
        ShowWindow(hwnd, SW_HIDE);
    }

    private static bool IsTrayClass(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(32);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    /// <summary>Explorer's own taskbar windows (Skyline Shell's tray host also owns a Shell_TrayWnd; it is skipped).</summary>
    private static List<IntPtr> ExplorerTrays()
    {
        var result = new List<IntPtr>();
        uint own = (uint)Environment.ProcessId;
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr hwnd = IntPtr.Zero;
            while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, cls, null)) != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == own || pid == 0) continue;
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    if (process.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) result.Add(hwnd);
                }
                catch (ArgumentException)
                {
                }
            }
        }
        // The primary taskbar first: ABM_GETSTATE/SETSTATE go to it.
        result.Sort((a, b) => IsPrimary(b).CompareTo(IsPrimary(a)));
        return result;

        static bool IsPrimary(IntPtr h)
        {
            var name = new System.Text.StringBuilder(32);
            GetClassName(h, name, name.Capacity);
            return name.ToString() == "Shell_TrayWnd";
        }
    }

    private static int GetState(IntPtr tray)
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
        return (int)AppBarService.SendMessage(ABM_GETSTATE, ref data).ToUInt32();
    }

    private static void SetState(IntPtr tray, int state)
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray, lParam = state };
        AppBarService.SendMessage(ABM_SETSTATE, ref data);
    }

    /// <summary>Without the in-process scope (other processes; the caller supplies it when needed).</summary>
    private static void SetStateDirect(IntPtr tray, int state)
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray, lParam = state };
        SHAppBarMessage(ABM_SETSTATE, ref data);
    }

    public void Dispose() => Restore();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
}
