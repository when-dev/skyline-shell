using System.Diagnostics;
using System.IO;
using System.Text;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>Tracks the foreground application through an EVENT_SYSTEM_FOREGROUND WinEvent hook (no polling).</summary>
internal sealed class ActiveWindowService : IDisposable
{
    private static readonly Dictionary<string, string> FriendlyOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["explorer"] = "File Explorer",
        ["StartMenuExperienceHost"] = "Start",
        ["SearchHost"] = "Search",
        ["SearchApp"] = "Search",
        ["ShellExperienceHost"] = "Windows",
        ["ShellHost"] = "Windows",
        ["LockApp"] = "Lock Screen",
        ["WindowsTerminal"] = "Terminal",
        ["msedge"] = "Microsoft Edge",
        ["Taskmgr"] = "Task Manager",
        ["SystemSettings"] = "Settings",
        ["ApplicationFrameHost"] = "App",
    };

    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _buffer = new(1024);
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private WinEventProc? _proc;
    private IntPtr _hook;

    /// <summary>Friendly name of the foreground app ("Desktop" for the desktop).</summary>
    public string Current { get; private set; } = "";

    /// <summary>Foreground top-level window (the desktop window when the desktop is active).</summary>
    public IntPtr Hwnd { get; private set; }

    public uint ProcessId { get; private set; }

    /// <summary>Executable of the foreground app, or null for the desktop / inaccessible processes.</summary>
    public string? ExePath { get; private set; }

    public bool IsDesktop { get; private set; }

    /// <summary>Raised when the foreground window or app changes.</summary>
    public event Action? Changed;

    public void Start()
    {
        _proc = OnWinEvent; // keep the delegate rooted for the hook's lifetime
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        Update(GetForegroundWindow());
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != IntPtr.Zero) Update(hwnd);
    }

    private void Update(IntPtr hwnd)
    {
        try
        {
            // Popups, flyouts and dialogs belong to the app window that owns them.
            var owner = GetAncestor(hwnd, 3 /* GA_ROOTOWNER */);
            if (owner != IntPtr.Zero) hwnd = owner;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == _ownPid) return;

            string cls = GetClass(hwnd);
            bool desktop = false;
            switch (cls)
            {
                case "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
                    or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "MultitaskingViewFrame":
                    return; // transient shell surfaces: keep showing the app the user came from
                case "Progman" or "WorkerW":
                    desktop = true;
                    break;
                case "ApplicationFrameWindow":
                    pid = ResolveFramePid(hwnd, pid);
                    break;
            }

            string? path = desktop ? null : WindowActions.GetProcessPath(pid);
            string name = desktop ? "Desktop" : path is null ? GetTitle(hwnd) ?? "" : FriendlyName(path);
            if (name.Length == 0) return;

            bool changed = hwnd != Hwnd || name != Current;
            Hwnd = hwnd;
            ProcessId = pid;
            ExePath = path;
            IsDesktop = desktop;
            Current = name;
            if (changed) Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Resolving the foreground app failed", ex);
        }
    }

    /// <summary>UWP apps: the real process owns a CoreWindow child of the ApplicationFrameHost window.</summary>
    internal static uint ResolveFramePid(IntPtr frame, uint framePid)
    {
        uint result = framePid;
        EnumChildWindows(frame, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint childPid);
            if (childPid == framePid) return true;
            result = childPid;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    internal static string FriendlyName(string path)
    {
        lock (NameCache)
        {
            if (NameCache.TryGetValue(path, out var cached)) return cached;
        }
        string exe = Path.GetFileNameWithoutExtension(path);
        string name = FriendlyOverrides.TryGetValue(exe, out var known) ? known : DescriptionOf(path) ?? Capitalize(exe);
        lock (NameCache) NameCache[path] = name;
        return name;
    }

    private static string? DescriptionOf(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            foreach (var candidate in new[] { info.FileDescription, info.ProductName })
            {
                string? text = candidate?.Trim();
                if (!string.IsNullOrEmpty(text) && !text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && text.Length <= 40)
                    return text;
            }
        }
        catch
        {
            // Some system binaries deny version-info access; fall back to the file name.
        }
        return null;
    }

    private static string Capitalize(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    private string GetClass(IntPtr hwnd)
    {
        _buffer.Clear();
        GetClassName(hwnd, _buffer, _buffer.Capacity);
        return _buffer.ToString();
    }

    private string? GetTitle(IntPtr hwnd)
    {
        _buffer.Clear();
        GetWindowText(hwnd, _buffer, _buffer.Capacity);
        return _buffer.Length > 0 ? _buffer.ToString() : null;
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }
}
