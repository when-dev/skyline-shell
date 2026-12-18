using System.Diagnostics;
using System.IO;
using System.Text;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.Views;
using SkylineShell.Views.Panels;
using static SkylineShell.Services.WindowActions;

namespace SkylineShell.ViewModels;

public enum MenuSource
{
    None,
    Win32,
    Automation,
    Generic,
}

/// <summary>What the menu area of the bar shows for the current foreground app.</summary>
public sealed class MenuBarState
{
    public MenuSource Source { get; init; }
    public IntPtr Hwnd { get; init; }
    public uint ProcessId { get; init; }
    public string AppName { get; init; } = "";
    public string? ExePath { get; init; }
    internal IntPtr Win32Menu { get; init; }
    public IReadOnlyList<string> Titles { get; init; } = [];

    /// <summary>Menus beyond the app's own (e.g. a generic Window menu after Win32 menus).</summary>
    public IReadOnlyList<string> ExtraTitles { get; init; } = [];

    /// <summary>The app runs elevated: our input and window messages would be blocked.</summary>
    public bool Blocked { get; init; }
}

/// <summary>Builds the File/Edit/View/Window/Help style menus and the app menu.</summary>
internal static class AppMenus
{
    public static readonly string[] GenericTitles = ["Edit", "View", "Window", "Help"];

    /// <summary>Synchronous detection: Win32 menu bar, otherwise generic (automation is probed separately).</summary>
    public static MenuBarState Detect()
    {
        var active = App.ActiveWindow;
        if (active.IsDesktop || active.Hwnd == IntPtr.Zero) return new MenuBarState { Source = MenuSource.None, AppName = active.Current };

        bool blocked = IsBlockedByUipi(active.ProcessId);
        if (!blocked && MenuReader.GetWin32Titles(active.Hwnd, out var menu) is { } titles)
        {
            return new MenuBarState
            {
                Source = MenuSource.Win32, Hwnd = active.Hwnd, ProcessId = active.ProcessId, AppName = active.Current, ExePath = active.ExePath,
                Win32Menu = menu, Titles = titles, ExtraTitles = titles.Contains("Window", StringComparer.OrdinalIgnoreCase) ? [] : ["Window"],
            };
        }
        return Generic(active.Hwnd, active.ProcessId, active.Current, active.ExePath, blocked);
    }

    public static MenuBarState Generic(IntPtr hwnd, uint pid, string app, string? exe, bool blocked) => new()
    {
        Source = MenuSource.Generic, Hwnd = hwnd, ProcessId = pid, AppName = app, ExePath = exe, Blocked = blocked,
        // Elevated apps ignore our keystrokes and window commands, so only Help stays honest.
        Titles = blocked ? ["Help"] : GenericTitles,
    };

    public static async Task<IReadOnlyList<MenuEntry>?> BuildAsync(MenuBarState state, string title)
    {
        bool own = state.Titles.Contains(title) && state.Source is MenuSource.Win32 or MenuSource.Automation;
        if (own && state.Source == MenuSource.Win32)
        {
            int index = state.Titles.ToList().IndexOf(title);
            return FromData(MenuReader.ReadWin32Popup(state.Hwnd, state.Win32Menu, index),
                id => MenuReader.InvokeWin32(state.Hwnd, id), state.Hwnd);
        }
        if (own && state.Source == MenuSource.Automation)
        {
            var data = await MenuReader.ReadAutomationMenuAsync(state.Hwnd, title);
            if (data is null) return null;
            return data.Select(d => d.IsSeparator ? MenuEntry.Separator() : MenuEntry.Item(d.Text, async () =>
            {
                await FocusAndWaitAsync(state.Hwnd);
                await MenuReader.InvokeAutomationAsync(state.Hwnd, title, d.Text);
            }, d.Shortcut, d.Enabled, d.Checked)).ToList();
        }
        return title switch
        {
            "Edit" => EditMenu(state),
            "View" => ViewMenu(state),
            "Window" => WindowMenu(state),
            "Help" => HelpMenu(state),
            _ => null,
        };
    }

    private static List<MenuEntry> FromData(IEnumerable<MenuItemData> items, Action<uint> invoke, IntPtr hwnd) => items
        .Select(d => d.IsSeparator ? MenuEntry.Separator()
            : d.Children is { Count: > 0 } ? new MenuEntry { Text = d.Text, IsEnabled = d.Enabled, Children = FromData(d.Children, invoke, hwnd) }
            : MenuEntry.Item(d.Text, async () =>
            {
                await FocusAndWaitAsync(hwnd);
                invoke(d.Id);
            }, d.Shortcut, d.Enabled, d.Checked))
        .ToList();

    private static MenuEntry Keys(MenuBarState s, string text, string shortcut, params ushort[] keys) =>
        MenuEntry.Item(text, async () =>
        {
            if (await FocusAndWaitAsync(s.Hwnd)) SendChord(keys);
        }, shortcut);

    private static List<MenuEntry> EditMenu(MenuBarState s) =>
    [
        Keys(s, "Undo", "Ctrl+Z", VK_CONTROL, 'Z'),
        Keys(s, "Redo", "Ctrl+Y", VK_CONTROL, 'Y'),
        MenuEntry.Separator(),
        Keys(s, "Cut", "Ctrl+X", VK_CONTROL, 'X'),
        Keys(s, "Copy", "Ctrl+C", VK_CONTROL, 'C'),
        Keys(s, "Paste", "Ctrl+V", VK_CONTROL, 'V'),
        Keys(s, "Select All", "Ctrl+A", VK_CONTROL, 'A'),
        MenuEntry.Separator(),
        Keys(s, "Find…", "Ctrl+F", VK_CONTROL, 'F'),
        MenuEntry.Separator(),
        MenuEntry.Caption($"Sent to {s.AppName} as keyboard shortcuts."),
    ];

    private static List<MenuEntry> ViewMenu(MenuBarState s) =>
    [
        Keys(s, "Enter Full Screen", "F11", VK_F11),
        MenuEntry.Separator(),
        Keys(s, "Zoom In", "Ctrl++", VK_CONTROL, VK_OEM_PLUS),
        Keys(s, "Zoom Out", "Ctrl+−", VK_CONTROL, VK_OEM_MINUS),
        Keys(s, "Actual Size", "Ctrl+0", VK_CONTROL, '0'),
        MenuEntry.Separator(),
        Keys(s, "Reload", "F5", VK_F5),
        MenuEntry.Separator(),
        MenuEntry.Caption($"Sent to {s.AppName} as keyboard shortcuts."),
    ];

    private static List<MenuEntry> WindowMenu(MenuBarState s)
    {
        IntPtr hwnd = s.Hwnd;
        var entries = new List<MenuEntry>
        {
            MenuEntry.Item("Minimize", () => Minimize(hwnd), "Win+↓"),
            MenuEntry.Item(NativeMethods.IsZoomed(hwnd) ? "Restore" : "Maximize", () => ToggleMaximize(hwnd), "Win+↑"),
            MenuEntry.Separator(),
            Keys(s, "Snap Left", "Win+←", VK_LWIN, VK_LEFT),
            Keys(s, "Snap Right", "Win+→", VK_LWIN, VK_RIGHT),
        };
        if (MonitorHelper.GetMonitors().Count > 1)
            entries.Add(Keys(s, "Move to Next Display", "Win+Shift+→", VK_LWIN, VK_SHIFT, VK_RIGHT));
        bool topmost = IsTopmost(hwnd);
        entries.Add(MenuEntry.Separator());
        entries.Add(MenuEntry.Item("Always on Top", () => SetTopmost(hwnd, !topmost), isChecked: topmost));
        entries.Add(MenuEntry.Separator());
        entries.Add(MenuEntry.Item("Close Window", () => Close(hwnd), "Alt+F4"));
        return entries;
    }

    private static List<MenuEntry> HelpMenu(MenuBarState s)
    {
        var entries = new List<MenuEntry>();
        if (s.ExePath is { } exe)
            entries.Add(MenuEntry.Item($"Show {s.AppName} in File Explorer", () => SystemActions.Open("explorer.exe", $"/select,\"{exe}\"")));
        entries.Add(MenuEntry.Item($"Search the Web for “{s.AppName}”",
            () => SystemActions.Open("https://www.google.com/search?q=" + Uri.EscapeDataString(s.AppName + " help"))));
        if (s.Blocked)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Caption($"{s.AppName} runs as administrator, so Skyline Shell can't send it menu commands."));
        }
        return entries;
    }

    // ---------------- App menu (bold app name) ----------------

    public static IReadOnlyList<MenuEntry>? AppMenu()
    {
        var active = App.ActiveWindow;
        if (active.IsDesktop || active.Hwnd == IntPtr.Zero) return null;
        string name = active.Current;
        string? exe = active.ExePath;
        uint pid = active.ProcessId;
        IntPtr hwnd = active.Hwnd;
        string key = AppWindows.KeyFor(pid);

        var entries = new List<MenuEntry>
        {
            MenuEntry.Item($"About {name}", () => ShowAbout(name, exe), enabled: exe != null),
            MenuEntry.Separator(),
            MenuEntry.Item($"Hide {name}", () =>
            {
                foreach (var w in WindowsOf(key, pid, hwnd)) Minimize(w);
            }),
            MenuEntry.Item("Hide Others", () =>
            {
                foreach (var w in AppWindows.Enumerate().Where(w => w.Key != key && w.ProcessId != pid)) Minimize(w.Hwnd);
            }),
            MenuEntry.Separator(),
            MenuEntry.Item($"Quit {name}", () => QuitAsync(name, exe, key, pid, hwnd), "Alt+F4"),
        };
        return entries;
    }

    private static List<IntPtr> WindowsOf(string? key, uint pid, IntPtr fallback)
    {
        var windows = AppWindows.Enumerate().Where(w => (key != null && w.Key == key) || w.ProcessId == pid).Select(w => w.Hwnd).ToList();
        if (windows.Count == 0) windows.Add(fallback);
        return windows;
    }

    /// <summary>Asks every window of the app to close (WM_CLOSE); offers to force quit only if it is still there after 5 s.</summary>
    private static async Task QuitAsync(string name, string? exe, string? key, uint pid, IntPtr hwnd)
    {
        bool isShell = exe != null && Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        var windows = WindowsOf(key, pid, hwnd);
        foreach (var w in windows) Close(w);

        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(250);
            if (!windows.Any(w => NativeMethods.IsWindow(w) && NativeMethods.IsWindowVisible(w))) return;
        }
        if (isShell) return; // never force-kill the Windows shell

        // Only the processes that own windows which refused to close (not every instance of the exe).
        var stubborn = windows
            .Where(w => NativeMethods.IsWindow(w) && NativeMethods.IsWindowVisible(w))
            .Select(w =>
            {
                NativeMethods.GetWindowThreadProcessId(w, out uint owner);
                return owner;
            })
            .Where(owner => owner != 0)
            .Distinct()
            .ToList();
        if (stubborn.Count == 0) return;

        NativeMethods.GetCursorPos(out var pt);
        PanelHost.Instance.OpenCentered("force-quit", () => new ConfirmPanel
        {
            DataContext = new ConfirmViewModel(
                $"{name} hasn't quit",
                "It may be waiting for you, for example to save changes. Force quitting loses unsaved work.",
                "Force Quit",
                () => ForceQuit(stubborn)),
        }, pt.X, pt.Y, sticky: true);
    }

    private static void ForceQuit(IEnumerable<uint> pids)
    {
        foreach (uint pid in pids)
        {
            if (pid == Environment.ProcessId) continue;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                process.Kill();
            }
            catch (Exception ex)
            {
                Log.Error($"Force quitting process {pid} failed", ex);
            }
        }
    }

    private static void ShowAbout(string name, string? exe)
    {
        if (exe is null) return;
        NativeMethods.GetCursorPos(out var pt);
        PanelHost.Instance.OpenCentered("about-app", () => new AboutPanel { DataContext = AboutViewModel.ForApp(name, exe) }, pt.X, pt.Y);
    }
}
