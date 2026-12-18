using System.IO;
using System.Text;
using SkylineShell.Interop;
using Microsoft.Win32;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Which windows belong to an app, for a launch command (quick launch) or a pin. Launch paths are not enough: Windows
/// Terminal starts through the wt.exe App Execution Alias but its windows belong to WindowsTerminal.exe
/// (CASCADIA_HOSTING_WINDOW_CLASS, AUMID Microsoft.WindowsTerminal_8wekyb3d8bbwe!App); Explorer's process also owns the
/// desktop and the taskbar. A window matches by its AppUserModelID, else its process executable name, and, where the
/// app needs it, its window class.
/// </summary>
internal sealed class AppMatcher
{
    /// <summary>Packaged apps started through an App Execution Alias: alias → (AUMID, executable name, window class).</summary>
    private static readonly Dictionary<string, (string Aumid, string Exe, string? Class)> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wt"] = ("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "WindowsTerminal", "CASCADIA_HOSTING_WINDOW_CLASS"),
        ["wtpreview"] = ("Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe!App", "WindowsTerminal", "CASCADIA_HOSTING_WINDOW_CLASS"),
        ["notepad"] = ("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad", null),
        ["calc"] = ("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "CalculatorApp", null),
    };

    public HashSet<string> ExeNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Aumid { get; private set; }
    public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);

    /// <summary>Full path of the app's executable when known (App Paths or an existing file): used to find its processes.</summary>
    public string? ExePath { get; private set; }

    /// <summary>The command has no app window (a URL or a folder): it is always just opened.</summary>
    public bool IsDocument { get; private set; }

    public static AppMatcher For(string command)
    {
        var matcher = new AppMatcher();
        string expanded = Environment.ExpandEnvironmentVariables(command.Trim().Trim('"'));
        if (expanded.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
        {
            matcher.Aumid = expanded[@"shell:AppsFolder\".Length..];
            return matcher;
        }
        if (expanded.Contains("://") || Directory.Exists(expanded))
        {
            matcher.IsDocument = true;
            return matcher;
        }
        string file = Path.GetFileName(expanded), bare = Path.GetFileNameWithoutExtension(file);
        if (bare.Length == 0)
        {
            matcher.IsDocument = true;
            return matcher;
        }
        matcher.ExeNames.Add(bare);
        if (Aliases.TryGetValue(bare, out var alias))
        {
            matcher.Aumid = alias.Aumid;
            matcher.ExeNames.Add(alias.Exe);
            if (alias.Class != null) matcher.Classes.Add(alias.Class);
        }
        if (bare.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            // Explorer's process also owns the desktop and the taskbar: only folder windows count.
            matcher.Classes.Add("CabinetWClass");
            matcher.Aumid = AppIdentity.ExplorerAumid;
            matcher.ExePath = AppIdentity.ExplorerPath;
        }
        if (File.Exists(expanded) && Path.IsPathRooted(expanded)) matcher.ExePath ??= expanded;
        // App Paths may point to an executable with a different name (a launcher stub) and gives its full path.
        if (AppPath(file) is { } resolved)
        {
            matcher.ExeNames.Add(Path.GetFileNameWithoutExtension(resolved));
            if (!resolved.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) matcher.ExePath ??= resolved;
        }
        return matcher;
    }

    /// <summary>True when the window (process path, AUMID, class) belongs to this app.</summary>
    public bool Matches(string? exePath, string? aumid, string windowClass)
    {
        if (Classes.Count > 0 && !Classes.Contains(windowClass)) return false;
        if (Aumid != null && aumid != null && Aumid.Equals(aumid, StringComparison.OrdinalIgnoreCase)) return true;
        return exePath != null && ExeNames.Contains(Path.GetFileNameWithoutExtension(exePath));
    }

    /// <summary>
    /// The app's taskbar windows, most recently used first (Z order), including windows on other virtual desktops.
    /// The same eligibility rules as the dock (AppWindows.IsEligible).
    /// </summary>
    public List<TaskWindow> FindWindows()
    {
        var result = new List<TaskWindow>();
        if (IsDocument) return result;
        uint own = (uint)Environment.ProcessId;
        var buffer = new StringBuilder(256);
        EnumWindows((hwnd, _) =>
        {
            if (!AppWindows.IsEligible(hwnd, own, buffer, out uint pid, out bool cloaked)) return true;
            if (cloaked && !VirtualDesktops.IsOnOtherDesktop(hwnd)) return true; // a hidden UWP frame
            buffer.Clear();
            GetClassName(hwnd, buffer, buffer.Capacity);
            string cls = buffer.ToString();
            if (cls == "ApplicationFrameWindow") pid = ActiveWindowService.ResolveFramePid(hwnd, pid);
            string? path = WindowActions.GetProcessPath(pid);
            string? aumid = AppIdentity.WindowAumid(hwnd) ?? WindowActions.GetPackagedAppId(pid);
            if (aumid is null && path != null && path.Equals(AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase)) aumid = AppIdentity.ExplorerAumid;
            if (!Matches(path, aumid, cls)) return true;
            result.Add(new TaskWindow
            {
                Hwnd = hwnd,
                ProcessId = pid,
                ExePath = path,
                Aumid = aumid,
                Elevated = WindowActions.IsElevated(pid),
                OtherDesktop = cloaked,
                Title = WindowTitle(hwnd, buffer),
            });
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static string WindowTitle(IntPtr hwnd, StringBuilder buffer)
    {
        buffer.Clear();
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string? AppPath(string file)
    {
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file += ".exe";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{file}");
            if (key?.GetValue(null) is string path && path.Length > 0) return Environment.ExpandEnvironmentVariables(path.Trim('"'));
        }
        return null;
    }

    /// <summary>Arguments that make an app open a new window instead of focusing its existing one.</summary>
    public static (string? Target, string? Arguments) NewWindow(string exeName, string target, string? arguments) =>
        exeName.ToLowerInvariant() switch
        {
            "code" or "brave" or "chrome" or "msedge" or "obsidian" => (target, "--new-window"),
            "firefox" => (target, "-new-window"),
            "wt" or "windowsterminal" => ("wt.exe", "-w -1"),
            "explorer" => (AppIdentity.ExplorerPath, null),
            _ => (target, arguments),
        };
}
