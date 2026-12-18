using System.Runtime.InteropServices;
using System.Text;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>Operations on other applications' windows and processes.</summary>
internal static class WindowActions
{
    private static readonly bool SelfElevated = IsProcessElevated((uint)Environment.ProcessId);

    private const uint WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020, SC_RESTORE = 0xF120;
    private const uint GA_ROOTOWNER = 3;

    /// <summary>True when Skyline Shell itself runs as administrator.</summary>
    public static bool IsSelfElevated => SelfElevated;

    public static void Focus(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) Restore(hwnd);
        SetForegroundWindow(hwnd);
    }

    /// <summary>Brings the window to the foreground and waits (briefly) until it really is, so input goes to it.</summary>
    public static async Task<bool> FocusAndWaitAsync(IntPtr hwnd)
    {
        Focus(hwnd);
        for (int i = 0; i < 20; i++)
        {
            if (GetForegroundWindow() == hwnd) return true;
            await Task.Delay(15);
        }
        return GetForegroundWindow() == hwnd;
    }

    /// <summary>
    /// Minimizes a window. ShowWindowAsync never blocks (also not on a hung window), but UIPI refuses it for windows of
    /// elevated apps (Task Manager); a posted WM_SYSCOMMAND SC_MINIMIZE does pass UIPI, so that is the fallback.
    /// </summary>
    public static void Minimize(IntPtr hwnd)
    {
        if (!ShowWindowAsync(hwnd, SW_MINIMIZE))
            PostMessage(hwnd, WM_SYSCOMMAND, new IntPtr(SC_MINIMIZE), IntPtr.Zero);
    }

    private static IntPtr _lastRestored;
    private static long _lastRestoredAt;

    /// <summary>
    /// Restores a minimized window to the state it had before: SW_RESTORE on an iconic window uses the window's own
    /// placement, so a maximized window (WPF_RESTORETOMAXIMIZED) comes back maximized and a snapped or normal one to its
    /// previous rectangle. It must be sent exactly once: ShowWindowAsync is asynchronous, the window still reports
    /// IsIconic for a moment, and a second SW_RESTORE would un-maximize it (Brave came back as its half-screen normal
    /// rectangle). Repeated calls for the same window within 600 ms are therefore ignored, and nothing ever moves or
    /// sizes an iconic window. Like <see cref="Minimize"/> it falls back to WM_SYSCOMMAND SC_RESTORE for elevated apps.
    /// </summary>
    public static void Restore(IntPtr hwnd)
    {
        long now = Environment.TickCount64;
        if (hwnd == _lastRestored && now - _lastRestoredAt < 600) return;
        if (!IsIconic(hwnd)) return;
        _lastRestored = hwnd;
        _lastRestoredAt = now;
        TaskWindowService.SuppressAttention(hwnd); // a refused activation makes Windows flash it: not the app's request
        if (!ShowWindowAsync(hwnd, SW_RESTORE))
            PostMessage(hwnd, WM_SYSCOMMAND, new IntPtr(SC_RESTORE), IntPtr.Zero);
    }

    /// <summary>The window has not processed messages for about 5 seconds (Windows' "Not responding").</summary>
    public static bool IsHung(IntPtr hwnd) => IsHungAppWindow(hwnd);

    /// <summary>
    /// The window to activate for <paramref name="hwnd"/>: its last active owned popup (an open modal dialog belongs to its
    /// owner app and must come forward with it), else the window itself.
    /// </summary>
    public static IntPtr ActivationTarget(IntPtr hwnd)
    {
        IntPtr popup = GetLastActivePopup(hwnd);
        return popup != IntPtr.Zero && popup != hwnd && IsWindowVisible(popup) && IsWindowEnabled(popup) ? popup : hwnd;
    }

    /// <summary>True when <paramref name="foreground"/> is <paramref name="hwnd"/> or one of its owned windows (a dialog).</summary>
    public static bool IsSameTopLevel(IntPtr foreground, IntPtr hwnd) =>
        foreground != IntPtr.Zero && (foreground == hwnd || GetAncestor(foreground, GA_ROOTOWNER) == hwnd);

    /// <summary>A borderless window that covers its whole monitor (a full-screen video, presentation or game).</summary>
    public static bool IsFullScreen(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect)) return false;
        const int GWL_STYLE = -16;
        const long WS_CAPTION = 0x00C00000;
        if ((GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_CAPTION) == WS_CAPTION) return false;
        var monitor = Interop.MonitorHelper.FromPoint((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        return monitor != null && rect.Left <= monitor.Bounds.Left && rect.Top <= monitor.Bounds.Top
               && rect.Right >= monitor.Bounds.Right && rect.Bottom >= monitor.Bounds.Bottom;
    }

    /// <summary>Ends the process that owns a hung window ("Force Quit").</summary>
    public static void ForceQuit(uint pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            Log.Info($"Force quitting {process.ProcessName} ({pid})");
            process.Kill();
        }
        catch (Exception ex)
        {
            Log.Error($"Force quit of {pid} failed", ex);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    public static void ToggleMaximize(IntPtr hwnd) => ShowWindowAsync(hwnd, IsZoomed(hwnd) ? SW_RESTORE : SW_MAXIMIZE);

    /// <summary>Asks the window to close; UIPI drops WM_CLOSE to elevated apps, while WM_SYSCOMMAND SC_CLOSE passes.</summary>
    public static void Close(IntPtr hwnd)
    {
        if (!PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
            PostMessage(hwnd, WM_SYSCOMMAND, new IntPtr(0xF060 /* SC_CLOSE */), IntPtr.Zero);
    }

    public static bool IsTopmost(IntPtr hwnd) => (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;

    public static void SetTopmost(IntPtr hwnd, bool topmost) =>
        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>True when the target runs elevated and we do not: UIPI then blocks our input and most messages.</summary>
    public static bool IsBlockedByUipi(uint pid) => !SelfElevated && IsProcessElevated(pid);

    /// <summary>True when the process runs as administrator (or cannot even be queried).</summary>
    public static bool IsElevated(uint pid) => IsProcessElevated(pid);

    public static string? GetProcessPath(uint pid)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>AppUserModelID of a packaged (Store/UWP/MSIX) process, or null.</summary>
    public static string? GetPackagedAppId(uint pid)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            int length = 0;
            if (GetApplicationUserModelId(process, ref length, null) != 122 /* ERROR_INSUFFICIENT_BUFFER */ || length <= 0) return null;
            var buffer = new StringBuilder(length);
            return GetApplicationUserModelId(process, ref length, buffer) == 0 ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool IsProcessElevated(uint pid)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return true; // cannot even query it: treat as protected
        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return true;
            try
            {
                return GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _) && elevated != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // Virtual keys used by the generic menus.
    public const ushort VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_MENU = 0x12, VK_LWIN = 0x5B;
    public const ushort VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_F5 = 0x74, VK_F11 = 0x7A;
    public const ushort VK_OEM_PLUS = 0xBB, VK_OEM_MINUS = 0xBD;

    /// <summary>Presses the keys in order and releases them in reverse (a chord such as Ctrl+Shift+Z).</summary>
    public static void SendChord(params ushort[] keys)
    {
        var inputs = new INPUT[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            inputs[i] = Key(keys[i], down: true);
            inputs[keys.Length * 2 - 1 - i] = Key(keys[i], down: false);
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort vk, bool down)
    {
        uint flags = down ? 0 : KEYEVENTF_KEYUP;
        if (vk is >= 0x21 and <= 0x2E or VK_LWIN) flags |= KEYEVENTF_EXTENDEDKEY; // navigation keys
        return new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } } };
    }
}
