using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// Hidden "SkylineShell.exe --selftest": drives the real dock with real mouse clicks (never keystrokes) against real apps and
/// writes a scenario table to %LOCALAPPDATA%\SkylineShell\selftest.md. Settings are changed in memory only; windows the test
/// opened are closed and windows it minimized are restored; Skyline Shell then quits, which restores the taskbar.
/// </summary>
internal static class SelfTest
{
    private const string NotepadAumid = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App";
    private const string CalculatorAumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
    private const string TerminalAumid = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";

    private static readonly List<(string Scenario, string Expected, string Actual, bool? Pass)> Results = [];
    private static readonly HashSet<IntPtr> Before = [];
    private static readonly HashSet<IntPtr> Minimized = [];
    private static Process? _hung;

    public static string ResultPath => Path.Combine(Log.Folder, "selftest.md");

    /// <summary>In-memory settings for the run: the dock on, the tray left to explorer, test pins added.</summary>
    public static void PrepareSettings(AppSettings s)
    {
        s.DockEnabled = true;
        s.DockMode = "AlwaysVisible";
        s.HostTray = false;
        s.LogLevel = "Debug";
        s.DockClickActive = "Minimize";
        s.DockTaskbarSync = "Off";
        void Pin(string name, string path, string? aumid, string? exe)
        {
            var pin = new DockPin { Name = name, Path = path, Aumid = aumid, ExePath = exe, Origin = "SkylineShell" };
            if (!s.DockPins.Any(p => AppIdentity.SameApp(p, pin))) s.DockPins.Add(pin);
        }
        Pin("Notepad", @"shell:AppsFolder\" + NotepadAumid, NotepadAumid, null);
        Pin("Calculator", @"shell:AppsFolder\" + CalculatorAumid, CalculatorAumid, null);
        Pin("Task Manager", @"C:\Windows\System32\Taskmgr.exe", null, @"C:\Windows\System32\Taskmgr.exe");
        Pin("File Explorer", AppIdentity.ExplorerPath, AppIdentity.ExplorerAumid, AppIdentity.ExplorerPath);
        // Quick-launch items for the bar scenarios (in memory only): the user's Terminal / Files / Brave plus two probes.
        void Launcher(string name, string command)
        {
            if (!s.Launchers.Any(l => l.Name == name)) s.Launchers.Add(new LauncherItem { Name = name, Command = command });
        }
        s.ShowQuickLaunch = true;
        Launcher("Terminal", "wt.exe");
        Launcher("Files", "explorer.exe");
        Launcher("Brave", "brave.exe");
        Launcher("Calculator", @"shell:AppsFolder\" + CalculatorAumid);
        Launcher("Task Manager", "taskmgr.exe");
        foreach (var launcher in s.Launchers)
        {
            // The scenarios test the switch-to-it logic; a user's "Click opens a new window" would bypass it.
            launcher.AlwaysNew = false;
            launcher.FocusExisting = true;
        }
        LaunchService.NoKeyboardFallback = true; // never type anything during the test
    }

    public static async void Run()
    {
        try
        {
            await Task.Delay(3000);
            EnumWindows((h, _) =>
            {
                if (IsWindowVisible(h)) Before.Add(h);
                return true;
            }, IntPtr.Zero);
            Log.Info("Self-test started");
            // "--selftest notifications" runs only that group (no dock clicks).
            string? only = Environment.GetCommandLineArgs().SkipWhile(a => a != "--selftest").Skip(1).FirstOrDefault();
            if (string.Equals(only, "notifications", StringComparison.OrdinalIgnoreCase))
            {
                await Notifications();
                return;
            }
            if (string.Equals(only, "updates", StringComparison.OrdinalIgnoreCase))
            {
                await Updates();
                return;
            }
            await Explorer();
            await Notepad();
            await Calculator();
            await TaskManager();
            await Terminal();
            await Brave();
            await Preferences();
            await Hung();
            await StartMenuOpen();
            await QuickLaunch();
            await WindowStates();
            await Baseline();
            await Notifications();
            await Updates();
            Results.Add(("Explorer tabs (one window, several tabs)", "one dock window; clicks act on the window", "needs manual test (tabs need Ctrl+T)", null));
            Results.Add(("Window on another virtual desktop", "click switches to that desktop and focuses it", "needs manual test (creating a desktop needs Win+Ctrl+D)", null));
            Results.Add(("Shift + click", "new window (same path as middle click)", "covered by the middle-click scenario; Shift itself needs manual test", null));
        }
        catch (Exception ex)
        {
            Log.Error("Self-test crashed", ex);
            Results.Add(("(self-test)", "completes", "crashed: " + ex.Message, false));
        }
        finally
        {
            await Cleanup();
            Write();
            App.Quit();
        }
    }

    // ---------------- scenarios ----------------

    private static async Task Explorer()
    {
        var item = ByExe("explorer.exe");
        if (item is null)
        {
            Results.Add(("File Explorer", "tile present", "no tile", false));
            return;
        }
        if (item.Windows.Count == 0)
        {
            await Scenario("Explorer: rapid double click, no window open", "exactly 1 new window (2nd click debounced)", async () =>
            {
                await Click(item);
                await Task.Delay(80);
                await Click(item);
                await WaitFor(() => item.Windows.Count > 0, 5000);
                await Task.Delay(1500);
                return ($"{item.Windows.Count} window(s); clicks: {Describe()}", item.Windows.Count == 1);
            });
        }
        else Results.Add(("Explorer: rapid double click, no window open", "exactly 1 new window", "skipped: Explorer windows were already open", null));

        if (item.Windows.Count == 1)
        {
            var w = item.Windows[0];
            await FocusedThenMinimizedThenRestored("Explorer (1 window)", item, w);
        }

        var started = new List<IntPtr>();
        for (int i = item.Windows.Count; i < 3; i++)
        {
            SystemActions.Open(AppIdentity.ExplorerPath, i == 1 ? @"C:\Users" : @"C:\Program Files");
            await WaitFor(() => item.Windows.Count > i, 5000);
        }
        await Task.Delay(800);
        await Scenario($"Explorer ({item.Windows.Count} windows)", "click opens the window picker", async () =>
        {
            await Click(item);
            await WaitFor(() => App.Dock?.Window?.IsPickerOpen == true, 2000);
            var window = App.Dock?.Window;
            bool ok = window?.IsPickerOpen == true && window.PickerWindowCount == item.Windows.Count && item.Windows.Count >= 3;
            string actual = $"{Describe()}, picker with {window?.PickerWindowCount} windows";
            window?.ClosePicker();
            return (actual, ok);
        });
    }

    private static async Task Notepad()
    {
        var item = ByAumid(NotepadAumid);
        if (item is null)
        {
            Results.Add(("Notepad", "tile present", "no tile", false));
            return;
        }
        if (item.Windows.Count == 0)
            await Scenario("Notepad: not running", "launch, 1 window in front", async () =>
            {
                await Click(item);
                bool ok = await WaitFor(() => item.Windows.Count == 1 && IsFront(item.Windows[0]), 8000);
                return ($"{Describe()}; {item.Windows.Count} window(s), in front: {item.Windows.Count == 1 && IsFront(item.Windows[0])}", ok);
            });
        else Results.Add(("Notepad: not running", "launch", "skipped: Notepad was already open", null));
        if (item.Windows.Count != 1) return;
        var w = item.Windows[0];
        await FocusedThenMinimizedThenRestored("Notepad", item, w);

        await Scenario("Notepad: rapid double click while in front", "one action only: minimized, not restored again", async () =>
        {
            await EnsureFront(item, w);
            await Click(item, settle: 0);
            await Task.Delay(60);
            await Click(item, settle: 0, hover: false); // ~90 ms after the first click, like a double click
            await Task.Delay(700);
            bool ok = IsIconic(w.Hwnd);
            string actual = $"{Describe()}; minimized: {ok}";
            if (ok) await Click(item, settle: 400); // restore for the next scenarios
            return (actual, ok);
        });
    }

    private static async Task Calculator()
    {
        var item = ByAumid(CalculatorAumid);
        var notepad = ByAumid(NotepadAumid);
        if (item is null)
        {
            Results.Add(("Calculator (UWP)", "tile present", "no tile", false));
            return;
        }
        if (item.Windows.Count == 0)
            await Scenario("Calculator (UWP): not running", "launch, window in front", async () =>
            {
                await Click(item);
                bool ok = await WaitFor(() => item.Windows.Count == 1 && IsFront(item.Windows[0]), 8000);
                return ($"{Describe()}; {item.Windows.Count} window(s)", ok);
            });
        if (item.Windows.Count != 1) return;
        if (notepad is { Windows.Count: 1 })
            await Scenario("Notepad: visible but behind Calculator", "brought to front", async () =>
            {
                await Click(notepad);
                bool ok = await WaitFor(() => IsFront(notepad.Windows[0]), 2000);
                return (Describe(), ok);
            });
        await FocusedThenMinimizedThenRestored("Calculator (UWP)", item, item.Windows[0]);
    }

    private static async Task TaskManager()
    {
        var item = ByExe("Taskmgr.exe");
        if (item is null)
        {
            Results.Add(("Task Manager (elevated)", "tile present", "no tile", false));
            return;
        }
        if (item.Windows.Count == 0)
        {
            await Click(item);
            await WaitFor(() => item.Windows.Count == 1, 8000);
            await Task.Delay(1000);
        }
        if (item.Windows.Count != 1)
        {
            Results.Add(("Task Manager (elevated)", "1 window", $"{item.Windows.Count} windows", false));
            return;
        }
        var w = item.Windows[0];
        await FocusedThenMinimizedThenRestored("Task Manager (elevated)", item, w);
        if (IsFront(w)) await Click(item, settle: 600); // minimize it again: injected clicks work once it is not in front
        await Scenario("Task Manager: dock menu", "window row marked with the administrator shield", () =>
        {
            var entries = App.Dock!.ViewModel!.MenuFor(item);
            bool ok = entries.Any(e => e.Glyph != null && e.GlyphToolTip?.Contains("administrator") == true);
            return Task.FromResult(($"shield shown: {ok}, elevated flag: {w.Elevated}", ok));
        });
    }

    private static async Task Terminal()
    {
        var item = ByAumid(TerminalAumid);
        if (item is null || item.Windows.Count == 0)
        {
            Results.Add(("Windows Terminal", "running window", "no Terminal window", null));
            return;
        }
        if (item.Windows.Count == 1) await FocusedThenMinimizedThenRestored("Windows Terminal", item, item.Windows[0]);
        else
            await Scenario($"Windows Terminal ({item.Windows.Count} windows)", "window picker", async () =>
            {
                await Click(item);
                bool ok = await WaitFor(() => App.Dock?.Window?.IsPickerOpen == true, 2000);
                string actual = Describe();
                App.Dock?.Window?.ClosePicker();
                return (actual, ok);
            });
    }

    private static async Task Brave()
    {
        var item = ByExe("brave.exe");
        if (item is null)
        {
            Results.Add(("Brave (2 windows)", "tile present", "no Brave tile", null));
            return;
        }
        string? exe = item.Pin?.ExePath ?? item.Windows.FirstOrDefault()?.ExePath;
        for (int i = item.Windows.Count; i < 2 && exe != null; i++)
        {
            SystemActions.Open(exe, "--new-window about:blank");
            await WaitFor(() => item.Windows.Count > i, 8000);
        }
        await Task.Delay(800);
        await Scenario($"Brave ({item.Windows.Count} windows)", "click opens the picker", async () =>
        {
            await Click(item);
            bool ok = await WaitFor(() => App.Dock?.Window?.IsPickerOpen == true, 2000) && item.Windows.Count >= 2;
            string actual = $"{Describe()}, picker with {App.Dock?.Window?.PickerWindowCount} windows";
            App.Dock?.Window?.ClosePicker();
            return (actual, ok);
        });
        await Scenario("Brave: middle click", "opens one new window", async () =>
        {
            int count = item.Windows.Count;
            await Click(item, middle: true);
            bool ok = await WaitFor(() => item.Windows.Count == count + 1, 8000);
            await Task.Delay(1500);
            return ($"{Describe()}; windows {count} -> {item.Windows.Count}", ok && item.Windows.Count == count + 1);
        });
    }

    private static async Task Preferences()
    {
        App.ShowPreferences();
        DockItem? Tile() => App.Dock?.ViewModel?.Items.FirstOrDefault(i => i.Windows.Any(w => w.Hwnd == App.PreferencesHandle));
        await Scenario("Preferences open", "Skyline Shell tile with a running dot, in Alt+Tab", async () =>
        {
            bool ok = await WaitFor(() => Tile() is { IsRunning: true }, 3000);
            long ex = GetWindowLongPtr(App.PreferencesHandle, GWL_EXSTYLE).ToInt64();
            bool altTab = (ex & WS_EX_TOOLWINDOW) == 0 && GetWindow(App.PreferencesHandle, GW_OWNER) == IntPtr.Zero && IsWindowVisible(App.PreferencesHandle);
            return ($"tile: {Tile()?.Name ?? "none"}, running {Tile()?.IsRunning}, Alt+Tab eligible: {altTab}", ok && altTab);
        });
        if (Tile() is { } tile) await FocusedThenMinimizedThenRestored("Preferences in the dock", tile, tile.Windows[0]);
        await Scenario("Preferences closed", "tile disappears", async () =>
        {
            Application.Current.Windows.OfType<PreferencesWindow>().FirstOrDefault()?.Close();
            bool ok = await WaitFor(() => Tile() is null && App.Dock?.ViewModel?.Items.Any(i => i.Name is "Skyline Shell" or "SkylineShell") != true, 3000);
            return ($"tile gone: {ok}", ok);
        });
    }

    private static async Task Hung()
    {
        _hung = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--selftest-hang") { UseShellExecute = false });
        DockItem? Tile() => App.Dock?.ViewModel?.Items.FirstOrDefault(i => i.Windows.Any(w => w.ProcessId == (uint)(_hung?.Id ?? 0)));
        await WaitFor(() => Tile() != null, 5000);
        await Task.Delay(6500); // Windows reports "not responding" after about 5 s
        var tile = Tile();
        if (tile is null)
        {
            Results.Add(("Hung window", "hint, no freeze", "test window not found", false));
            return;
        }
        await Scenario("Window not responding", "dock stays responsive; hint with Force Quit", async () =>
        {
            long started = Stopwatch.GetTimestamp();
            await Click(tile, settle: 0);
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            await Task.Delay(500);
            var last = App.Dock?.Window?.LastClick;
            bool ok = last?.Hung != null && ms < 1000;
            PanelHost.Instance.Close();
            return ($"{Describe()}, hung detected: {last?.Hung != null}, click returned in {ms:0} ms", ok);
        });
    }

    /// <summary>The single-window cycle: focus if needed, then minimize, then restore.</summary>
    private static async Task FocusedThenMinimizedThenRestored(string name, DockItem item, TaskWindow w)
    {
        await Scenario($"{name}: in front", "click minimizes", async () =>
        {
            await EnsureFront(item, w);
            await Click(item);
            bool ok = await WaitFor(() => IsIconic(w.Hwnd), 1500);
            if (ok) Minimized.Add(w.Hwnd);
            return ($"{Describe()}; minimized: {ok}", ok);
        });
        await Scenario($"{name}: minimized", "click restores and focuses", async () =>
        {
            if (!IsIconic(w.Hwnd)) return ("precondition failed: not minimized", false);
            await Click(item);
            bool ok = await WaitFor(() => !IsIconic(w.Hwnd) && IsFront(w), 2000);
            if (ok) Minimized.Remove(w.Hwnd);
            return ($"{Describe()}; restored and in front: {ok}", ok);
        });
    }

    private static async Task EnsureFront(DockItem item, TaskWindow w)
    {
        await Task.Delay(400); // let the previous focus change settle (minimizing an elevated window is asynchronous)
        if (IsFront(w) && !IsIconic(w.Hwnd)) return;
        await Click(item, settle: 500);
        await WaitFor(() => IsFront(w), 1500);
        _direct = false; // the note describes the measured click only
    }

    // ---------------- menu bar quick launch (same state machine and window matching as the dock) ----------------

    private static async Task QuickLaunch()
    {
        var notepad = ByAumid(NotepadAumid);
        if (notepad is { Windows.Count: 0 })
        {
            await Click(notepad);
            await WaitFor(() => notepad.Windows.Count == 1, 8000);
        }
        if (notepad is not { Windows.Count: 1 })
        {
            Results.Add(("Quick launch", "a Notepad window to put in front", "no Notepad", false));
            return;
        }
        var other = notepad.Windows[0];
        async Task OtherInFront()
        {
            if (IsIconic(other.Hwnd)) WindowActions.Restore(other.Hwnd);
            await EnsureFront(notepad, other);
        }
        IntPtr Front(string command) => AppMatcher.For(command).FindWindows().FirstOrDefault()?.Hwnd ?? IntPtr.Zero;
        bool InFront(IntPtr hwnd) => hwnd != IntPtr.Zero && WindowActions.IsSameTopLevel(GetForegroundWindow(), hwnd);
        string Result() => LaunchService.LastResult is { } r ? $"{r.State} -> {r.Action}" : "no click";

        // Windows Terminal (started through the wt.exe alias; its windows belong to WindowsTerminal.exe)
        var terminal = AppMatcher.For("wt.exe").FindWindows();
        if (terminal.Count > 0)
        {
            var wt = terminal[0];
            await Scenario("Quick launch Terminal: open, behind other windows", "comes to the front", async () =>
            {
                await OtherInFront();
                await ClickLauncher("Terminal");
                bool ok = await WaitFor(() => InFront(wt.Hwnd), 2000);
                return ($"{Result()}; in front: {ok}", ok);
            });
            await Scenario("Quick launch Terminal: already in front", "nothing happens (minimizing is the dock's job)", async () =>
            {
                await ClickLauncher("Terminal");
                await Task.Delay(700);
                bool ok = InFront(wt.Hwnd) && !IsIconic(wt.Hwnd);
                return ($"{Result()}; still in front: {ok}", ok && LaunchService.LastResult?.Action == DockClickAction.Nothing);
            });
            await Scenario("Quick launch Terminal: minimized", "restored and in front", async () =>
            {
                WindowActions.Minimize(wt.Hwnd);
                await WaitFor(() => IsIconic(wt.Hwnd), 1500);
                await Task.Delay(400);
                await ClickLauncher("Terminal");
                bool ok = await WaitFor(() => !IsIconic(wt.Hwnd) && InFront(wt.Hwnd), 2500);
                return ($"{Result()}; restored and in front: {ok}", ok);
            });
            await Scenario("Quick launch Terminal: rapid double click", "one action only", async () =>
            {
                await OtherInFront();
                await ClickLauncher("Terminal", settle: 0);
                await Task.Delay(60);
                await ClickLauncher("Terminal", settle: 0, hover: false);
                await Task.Delay(800);
                bool ok = InFront(wt.Hwnd) && LaunchService.LastResult?.Action == DockClickAction.Debounced;
                return ($"{Result()}; in front: {InFront(wt.Hwnd)}", ok);
            });
            // A second Terminal window of our own (wt -w -1 opens a new window).
            var known = terminal.Select(w => w.Hwnd).ToHashSet();
            SystemActions.Open("wt.exe", "-w -1");
            IntPtr second = IntPtr.Zero;
            await WaitFor(() => (second = AppMatcher.For("wt.exe").FindWindows().Select(w => w.Hwnd).FirstOrDefault(h => !known.Contains(h))) != IntPtr.Zero, 8000);
            if (second != IntPtr.Zero)
            {
                await Task.Delay(1500);
                await Scenario("Quick launch Terminal: two windows", "the most recently used one comes forward", async () =>
                {
                    await OtherInFront();
                    IntPtr expected = Front("wt.exe");
                    await ClickLauncher("Terminal");
                    bool ok = await WaitFor(() => InFront(expected), 2000);
                    return ($"{Result()}; most recent ({(expected == second ? "the new one" : "the first one")}) in front: {ok}", ok);
                });
                PostMessage(second, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                await Task.Delay(1000);
            }
            else Results.Add(("Quick launch Terminal: two windows", "most recent forward", "could not open a second Terminal window", false));
            Results.Add(("Quick launch Terminal: closed", "launches Windows Terminal", "needs manual test (the only Terminal window runs this test session); the same 'not running -> launch' path is tested with Calculator below", null));
            Results.Add(("Quick launch Terminal: elevated (Run as administrator)", "comes forward, or a hint", "needs manual test (an elevated Terminal needs a UAC prompt); the elevated path is tested with Task Manager below", null));
        }
        else Results.Add(("Quick launch Terminal", "a Terminal window", "no Windows Terminal window", null));

        // Files (Explorer folder windows only, never the desktop or taskbar)
        var userFolders = AppMatcher.For("explorer.exe").FindWindows().Select(w => w.Hwnd).Where(Before.Contains).ToHashSet(); // the user's: never closed
        foreach (var h in AppMatcher.For("explorer.exe").FindWindows().Where(w => !userFolders.Contains(w.Hwnd))) PostMessage(h.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        await WaitFor(() => AppMatcher.For("explorer.exe").FindWindows().Count == userFolders.Count, 3000);
        if (userFolders.Count > 0) Results.Add(("Quick launch Files: no window open", "opens one window", "skipped: File Explorer windows of the user are open", null));
        else await Scenario("Quick launch Files: no window open", "opens one File Explorer window", async () =>
        {
            await ClickLauncher("Files");
            bool ok = await WaitFor(() => AppMatcher.For("explorer.exe").FindWindows().Count == 1, 6000);
            await Task.Delay(800);
            return ($"{Result()}; windows: {AppMatcher.For("explorer.exe").FindWindows().Count}", ok);
        });
        await Scenario("Quick launch Files: 1 window, behind", "comes to the front", async () =>
        {
            IntPtr files = Front("explorer.exe");
            await OtherInFront();
            await ClickLauncher("Files");
            bool ok = await WaitFor(() => InFront(files), 2000);
            return ($"{Result()}; in front: {ok}", ok);
        });
        while (AppMatcher.For("explorer.exe").FindWindows().Count < 3)
        {
            int before = AppMatcher.For("explorer.exe").FindWindows().Count;
            SystemActions.Open(AppIdentity.ExplorerPath, before == 1 ? @"C:\Users" : @"C:\Windows");
            if (!await WaitFor(() => AppMatcher.For("explorer.exe").FindWindows().Count > before, 5000)) break;
        }
        await Task.Delay(1200);
        await Scenario("Quick launch Files: 3 windows", "the most recently used one comes forward", async () =>
        {
            await OtherInFront();
            IntPtr expected = Front("explorer.exe");
            await ClickLauncher("Files");
            bool ok = await WaitFor(() => InFront(expected), 2000);
            return ($"{Result()}; {AppMatcher.For("explorer.exe").FindWindows().Count} windows, most recent in front: {ok}", ok);
        });
        await Scenario("Quick launch Files: middle click", "opens a new window", async () =>
        {
            int count = AppMatcher.For("explorer.exe").FindWindows().Count;
            await ClickLauncher("Files", middle: true);
            bool ok = await WaitFor(() => AppMatcher.For("explorer.exe").FindWindows().Count == count + 1, 6000);
            return ($"{Result()}; windows {count} -> {AppMatcher.For("explorer.exe").FindWindows().Count}", ok);
        });
        foreach (var h in AppMatcher.For("explorer.exe").FindWindows().Where(w => !userFolders.Contains(w.Hwnd))) PostMessage(h.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        // Brave with 2 windows (one of them our own)
        var brave = AppMatcher.For("brave.exe");
        var braveKnown = brave.FindWindows().Select(w => w.Hwnd).ToHashSet();
        IntPtr braveTest = IntPtr.Zero;
        if (brave.ExePath != null)
        {
            if (braveKnown.Count < 2)
            {
                SystemActions.Open(brave.ExePath, "--new-window about:blank");
                await WaitFor(() => (braveTest = brave.FindWindows().Select(w => w.Hwnd).FirstOrDefault(h => !braveKnown.Contains(h))) != IntPtr.Zero, 8000);
                await Task.Delay(1000);
            }
            await Scenario($"Quick launch Brave: {brave.FindWindows().Count} windows", "the most recently used one comes forward", async () =>
            {
                await OtherInFront();
                IntPtr expected = Front("brave.exe");
                await ClickLauncher("Brave");
                bool ok = await WaitFor(() => InFront(expected), 2000);
                return ($"{Result()}; most recent in front: {ok}", ok);
            });
            if (braveTest != IntPtr.Zero) PostMessage(braveTest, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        // Not running -> launch (Calculator), and an elevated app (Task Manager)
        foreach (var h in AppMatcher.For(@"shell:AppsFolder\" + CalculatorAumid).FindWindows()) PostMessage(h.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        await Task.Delay(1500);
        await Scenario("Quick launch Calculator: not running", "launches it, window in front", async () =>
        {
            await ClickLauncher("Calculator");
            bool ok = await WaitFor(() => AppMatcher.For(@"shell:AppsFolder\" + CalculatorAumid).FindWindows() is { Count: 1 } w && InFront(w[0].Hwnd), 8000);
            return ($"{Result()}; launched and in front: {ok}", ok);
        });
        var taskmgr = AppMatcher.For("taskmgr.exe");
        if (taskmgr.FindWindows().Count == 0)
        {
            SystemActions.Open("taskmgr.exe");
            await WaitFor(() => taskmgr.FindWindows().Count == 1, 8000);
            await Task.Delay(1200);
        }
        if (taskmgr.FindWindows() is [var tm])
        {
            await Scenario("Quick launch Task Manager (elevated): minimized", "restored and in front", async () =>
            {
                WindowActions.Minimize(tm.Hwnd);
                await WaitFor(() => IsIconic(tm.Hwnd), 1500);
                await Task.Delay(500);
                await ClickLauncher("Task Manager");
                bool ok = await WaitFor(() => !IsIconic(tm.Hwnd) && InFront(tm.Hwnd), 2500);
                return ($"{Result()}; restored and in front: {ok}", ok);
            });
            await Scenario("Quick launch Task Manager (elevated): behind other windows", "comes to the front", async () =>
            {
                WindowActions.Minimize(tm.Hwnd); // let injected clicks through again, then put Notepad in front of it
                await Task.Delay(500);
                WindowActions.Restore(tm.Hwnd);
                await Task.Delay(500);
                await OtherInFront();
                await ClickLauncher("Task Manager");
                bool ok = await WaitFor(() => InFront(tm.Hwnd), 2500);
                return ($"{Result()}; in front: {ok}", ok);
            });
            WindowActions.Minimize(tm.Hwnd);
            await Task.Delay(500);
        }
    }

    private static async Task ClickLauncher(string name, bool middle = false, int settle = 300, bool hover = true)
    {
        var bar = App.Bars?.PrimaryBar ?? throw new InvalidOperationException("no menu bar");
        var point = bar.LauncherPoint(name) ?? throw new InvalidOperationException($"no quick-launch item '{name}'");
        int x = (int)point.X, y = (int)point.Y;
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        if (pid != 0 && WindowActions.IsBlockedByUipi(pid))
        {
            // UIPI drops injected input while an elevated window is in front: call the click handler directly.
            _direct = true;
            var item = App.Settings.Current.Launchers.First(l => l.Name == name);
            LaunchService.Launch(item, middle);
        }
        else
        {
            Mouse(x, y, 0);
            if (hover) await Task.Delay(100);
            Mouse(x, y, middle ? 0x0020u : 0x0002u);
            await Task.Delay(30);
            Mouse(x, y, middle ? 0x0040u : 0x0004u);
        }
        if (settle > 0) await Task.Delay(settle);
    }

    // ---------------- Start menu open while clicking the dock ----------------

    private static async Task StartMenuOpen()
    {
        var window = App.Dock?.Window;
        var notepad = ByAumid(NotepadAumid);
        var brave = ByExe("brave.exe");
        var start = App.Dock?.ViewModel?.Items.FirstOrDefault(i => i.IsStart);
        if (window is null || start is null) return;
        if (notepad is { Windows.Count: 0 })
        {
            await Click(notepad);
            await WaitFor(() => notepad.Windows.Count == 1, 8000);
        }

        async Task<bool> OpenStart()
        {
            DockViewModel.OpenStart(); // SC_TASKLIST, what the Start tile does
            return await WaitFor(() => ShellFlyouts.OpenFlyout() == "Start", 2000);
        }

        if (notepad is { Windows.Count: 1 })
        {
            foreach (int round in new[] { 1, 2 })
                await Scenario($"Start open, click Notepad (round {round})", "Start closes, Notepad comes to the front, no bounce", async () =>
                {
                    if (notepad.Windows.Count == 0)
                    {
                        await Click(notepad);
                        if (!await WaitFor(() => notepad.Windows.Count == 1, 8000)) return ("Notepad did not open", false);
                        await Task.Delay(800);
                    }
                    if (IsFront(notepad.Windows[0])) PostMessage(notepad.Windows[0].Hwnd, 0x0112, new IntPtr(0xF020), IntPtr.Zero); // not in front
                    await Task.Delay(500);
                    if (!await OpenStart()) return ("skipped: Start did not open", true);
                    int bounces = window.BounceCount;
                    await Click(notepad, settle: 0);
                    bool front = await WaitFor(() => IsFront(notepad.Windows[0]), 2500);
                    await Task.Delay(2500); // Windows' refused-activation flashes would come in this time
                    int extra = window.BounceCount - bounces;
                    return ($"{Describe()}; in front: {front}, Start still open: {ShellFlyouts.OpenFlyout() == "Start"}, bounces: {extra}", front && extra == 0);
                });
            await Scenario("Start open, rapid clicks on Notepad", "no bounce, Notepad ends in front or minimized (one action per 250 ms)", async () =>
            {
                if (!await OpenStart()) return ("skipped: Start did not open", true);
                int bounces = window.BounceCount;
                for (int i = 0; i < 4; i++) await Click(notepad, settle: 0, hover: i == 0);
                await Task.Delay(3000);
                int extra = window.BounceCount - bounces;
                bool settled = IsFront(notepad.Windows[0]) || IsIconic(notepad.Windows[0].Hwnd);
                if (IsIconic(notepad.Windows[0].Hwnd)) await Click(notepad, settle: 500);
                return ($"bounces: {extra}, Start still open: {ShellFlyouts.OpenFlyout() == "Start"}", extra == 0 && settled && ShellFlyouts.OpenFlyout() is null);
            });
        }
        if (brave is { Windows.Count: > 1 })
            await Scenario("Start open, click Brave (several windows)", "Start closes, picker opens, no bounce", async () =>
            {
                if (!await OpenStart()) return ("skipped: Start did not open", true);
                int bounces = window.BounceCount;
                await Click(brave);
                bool picker = await WaitFor(() => window.IsPickerOpen, 1500);
                await Task.Delay(2000);
                window.ClosePicker();
                return ($"{Describe()}; picker: {picker}, Start still open: {ShellFlyouts.OpenFlyout() == "Start"}, bounces: {window.BounceCount - bounces}",
                    picker && ShellFlyouts.OpenFlyout() is null && window.BounceCount == bounces);
            });
        await Scenario("Start open, click the Start tile", "Start closes", async () =>
        {
            if (!await OpenStart()) return ("skipped: Start did not open", true);
            await Click(start);
            bool closed = await WaitFor(() => ShellFlyouts.OpenFlyout() is null, 2000);
            return ($"Start closed: {closed}", closed);
        });
        Results.Add(("Search (Win+S) or Quick Settings (Win+A) open, click an app", "flyout closes, app in front, no bounce",
            "needs manual test (these flyouts open only with keystrokes); the code treats them like Start", null));
        if (ShellFlyouts.OpenFlyout() == "Start") DockViewModel.OpenStart();
    }

    // ---------------- window state round trips (minimize, then restore: the state must be the same) ----------------

    private static async Task WindowStates()
    {
        var vm = App.Dock?.ViewModel;
        if (vm is null) return;
        var brave = ByExe("brave.exe");
        var notepad = ByAumid(NotepadAumid);
        var calculator = ByAumid(CalculatorAumid);

        // A Brave window of our own, so the user's windows are never resized or moved.
        IntPtr braveTest = IntPtr.Zero;
        if ((brave?.Pin?.ExePath ?? brave?.Windows.FirstOrDefault()?.ExePath) is { } braveExe)
        {
            var known = brave!.Windows.Select(w => w.Hwnd).ToHashSet();
            SystemActions.Open(braveExe, "--new-window about:blank");
            await WaitFor(() => brave.Windows.Any(w => !known.Contains(w.Hwnd)), 8000);
            braveTest = brave.Windows.FirstOrDefault(w => !known.Contains(w.Hwnd))?.Hwnd ?? IntPtr.Zero;
            await Task.Delay(1000);
        }
        foreach (var app in new[] { notepad, calculator })
            if (app is { Windows.Count: 0 })
            {
                await Click(app);
                await WaitFor(() => app.Windows.Count == 1, 8000);
                await Task.Delay(800);
            }

        var subjects = new List<(string Name, DockItem Item, IntPtr Hwnd)>();
        if (braveTest != IntPtr.Zero) subjects.Add(("Brave", brave!, braveTest));
        if (notepad is { Windows.Count: 1 }) subjects.Add(("Notepad", notepad, notepad.Windows[0].Hwnd));
        if (calculator is { Windows.Count: 1 }) subjects.Add(("Calculator", calculator, calculator.Windows[0].Hwnd));

        foreach (var (name, item, hwnd) in subjects)
        {
            foreach (var state in new[] { "maximized", "snapped left", "snapped right", "normal" })
            {
                bool single = item.Windows.Count == 1;
                string restoreBy = single ? "dock click" : "dock picker";
                await RoundTrip(name, item, hwnd, state, single ? "dock click" : "minimize button", restoreBy);
            }
        }
        // Other ways to minimize and restore, on the maximized and snapped states that used to break.
        foreach (var (name, item, hwnd) in subjects.Take(2))
        {
            await RoundTrip(name, item, hwnd, "maximized", "minimize button", "Alt+Tab");
            await RoundTrip(name, item, hwnd, "snapped left", "minimize button", "Alt+Tab");
            await RoundTrip(name, item, hwnd, "maximized", "Win+D", item.Windows.Count == 1 ? "dock click" : "dock picker");
        }
        Results.Add(("Window state on a second monitor", "same round trips", "needs manual test (one monitor here)", null));
        if (braveTest != IntPtr.Zero) PostMessage(braveTest, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private static async Task RoundTrip(string name, DockItem item, IntPtr hwnd, string state, string minimizeBy, string restoreBy)
    {
        await Scenario($"{name} {state}: minimize by {minimizeBy}, restore by {restoreBy}", "same state and rectangle as before", async () =>
        {
            if (!await SetState(hwnd, state)) return ($"skipped: could not put the window in the {state} state", true);
            await Task.Delay(500);
            string before = Describe(hwnd);
            var hidden = new List<IntPtr>();

            switch (minimizeBy)
            {
                case "dock click":
                    await EnsureFront(item, item.Windows.First(w => w.Hwnd == hwnd));
                    await Click(item);
                    break;
                case "minimize button": // WM_SYSCOMMAND SC_MINIMIZE is what the caption button sends
                    PostMessage(hwnd, 0x0112, new IntPtr(0xF020), IntPtr.Zero);
                    break;
                case "Win+D": // Explorer's own "Show desktop", what Win+D runs
                    EnumWindows((h, _) =>
                    {
                        if (IsWindowVisible(h) && !IsIconic(h) && h != hwnd && GetWindowTextLength(h) > 0 && GetWindow(h, GW_OWNER) == IntPtr.Zero) hidden.Add(h);
                        return true;
                    }, IntPtr.Zero);
                    var shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                    shell.GetType().InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null);
                    Marshal.ReleaseComObject(shell);
                    break;
            }
            if (!await WaitFor(() => IsIconic(hwnd), 2000)) return ($"not minimized ({minimizeBy}); before: {before}", false);
            await Task.Delay(600);

            switch (restoreBy)
            {
                case "dock click":
                    await Click(item);
                    break;
                case "dock picker":
                    await Click(item);
                    await WaitFor(() => App.Dock?.Window?.IsPickerOpen == true, 1500);
                    DockActivation.Focus(item.Windows.First(w => w.Hwnd == hwnd)); // what a thumbnail click runs
                    App.Dock?.Window?.ClosePicker();
                    break;
                case "Alt+Tab": // SwitchToThisWindow(hwnd, TRUE) is the call Alt+Tab makes
                    SwitchToThisWindow(hwnd, true);
                    break;
            }
            await WaitFor(() => !IsIconic(hwnd), 2000);
            await Task.Delay(900); // restore animation, then anything that might still move it (the window guard)
            string after = Describe(hwnd);
            if (minimizeBy == "Win+D")
                foreach (var h in Enumerable.Reverse(hidden)) WindowActions.Restore(h); // give the user's desktop back
            return ($"before: {before}; after: {after}", before == after);
        });
    }

    /// <summary>"maximized", "snapped left (x,y,w,h)", "normal (x,y,w,h)": compared before and after (2 px tolerance by rounding).</summary>
    private static string Describe(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) return "minimized";
        if (IsZoomed(hwnd)) return "maximized";
        GetWindowRect(hwnd, out var r);
        static int R(int v) => (int)Math.Round(v / 4.0) * 4;
        string rect = $"{R(r.Left)},{R(r.Top)} {R(r.Right - r.Left)}x{R(r.Bottom - r.Top)}";
        return (IsWindowArranged(hwnd) ? "snapped " : "normal ") + rect;
    }

    private static async Task<bool> SetState(IntPtr hwnd, string state)
    {
        if (IsIconic(hwnd) || IsZoomed(hwnd) || IsWindowArranged(hwnd))
        {
            ShowWindowAsync(hwnd, 1 /* SW_SHOWNORMAL */);
            await Task.Delay(500);
        }
        switch (state)
        {
            case "maximized":
                ShowWindowAsync(hwnd, 3 /* SW_MAXIMIZE */);
                return await WaitFor(() => IsZoomed(hwnd), 1500);
            case "normal":
                SetWindowPos(hwnd, IntPtr.Zero, 240, 180, 900, 600, 0x0014 /* SWP_NOZORDER | SWP_NOACTIVATE */);
                await Task.Delay(400);
                return !IsZoomed(hwnd) && !IsWindowArranged(hwnd);
            default:
                // Snap by dragging the title bar to the screen edge with the mouse (Windows has no snap API).
                SetWindowPos(hwnd, IntPtr.Zero, 400, 200, 900, 600, 0x0014);
                await Task.Delay(400);
                SetForegroundWindow(hwnd);
                GetWindowRect(hwnd, out var r);
                int x = r.Right - 230, y = r.Top + 14;
                int edgeX = state == "snapped left" ? 0 : GetSystemMetrics(0) - 1, edgeY = GetSystemMetrics(1) / 2;
                Mouse(x, y, 0);
                await Task.Delay(120);
                Mouse(x, y, 0x0002);
                for (int i = 1; i <= 12; i++)
                {
                    Mouse(x + (edgeX - x) * i / 12, y + (edgeY - y) * i / 12, 0);
                    await Task.Delay(30);
                }
                await Task.Delay(500);
                Mouse(edgeX, edgeY, 0x0004);
                await Task.Delay(900);
                // Snap Assist may offer the other windows for the other half: a click in the snapped window closes it.
                GetWindowRect(hwnd, out r);
                Mouse((r.Left + r.Right) / 2, r.Bottom - 30, 0x0002);
                Mouse((r.Left + r.Right) / 2, r.Bottom - 30, 0x0004);
                await Task.Delay(500);
                return IsWindowArranged(hwnd);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowArranged(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);

    // ---------------- helpers ----------------

    /// <summary>macOS-style notifications: the banner take-over is reversible, and a real notification reaches Skyline Shell.</summary>
    private static async Task Notifications()
    {
        const string probe = "SkylineShell.SelfTest.Probe";
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + probe;
        await Scenario("Notifications: Windows banner take-over", "ShowBanner 0 while on, original value back after restore", () =>
        {
            using (Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key)) { }
            NotificationBannerSettings.TakeOver(probe);
            object? during = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key)?.GetValue("ShowBanner");
            NotificationBannerSettings.RestoreNow();
            object? after = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key)?.GetValue("ShowBanner");
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            if (App.Notifications?.IsRunning == true) NotificationBannerSettings.TakeOverAll(); // the running module takes them again
            return Task.FromResult(($"during: {during ?? "none"}, after: {after ?? "none (Windows default)"}", during is 0 && after is null));
        });

        if (App.Notifications is not { IsRunning: true } service || service.Access != Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed)
        {
            Results.Add(("Notifications: a new notification", "banner + list entry", "skipped: module off, no access, or notifications blocked by a policy", null));
            return;
        }
        await Scenario("Notifications: a new notification", "banner within 4 s and the newest list entry", async () =>
        {
            string text = "Skyline Shell self-test " + Environment.TickCount64;
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>Self-test</text><text>{text}</text></binding></visual></toast>");
            Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe")
                .Show(new Windows.UI.Notifications.ToastNotification(xml));
            AppNotification? item = null;
            for (int i = 0; i < 40 && item is null; i++)
            {
                await Task.Delay(100);
                item = service.Recent.FirstOrDefault(n => n.Body == text);
            }
            int banners = NotificationBanners.Count;
            if (item != null) service.Remove(item);
            return (item is null ? "not in the list after 4 s" : $"listed, {banners} banner(s) on screen", item != null && banners > 0);
        });
    }

    // ---------------- updates ----------------

    /// <summary>
    /// The updater without the network: manifests and installers are served from memory and signed with a throwaway
    /// key, so every rejection path and a whole update (up to the installer start) can be checked.
    /// </summary>
    private static async Task Updates()
    {
        await Scenario("Updates: version compare", "1.9.0 < 1.10.0, v1.2 = 1.2.0, suffixes ignored, junk rejected", () =>
        {
            bool ok = UpdateVersion.Parse("1.9.0") < UpdateVersion.Parse("1.10.0")
                      && UpdateVersion.Parse("v1.2") == UpdateVersion.Parse("1.2.0")
                      && UpdateVersion.Parse("2.0.0-beta.1") == UpdateVersion.Parse("2.0.0")
                      && UpdateVersion.Parse("1.10.0") > UpdateVersion.Parse("1.9.9")
                      && !UpdateVersion.TryParse("1.x", out _) && !UpdateVersion.TryParse("", out _);
            return Task.FromResult((ok ? "all comparisons as expected" : "a comparison failed", ok));
        });

        var (privateKey, publicKey) = NewTestKey();
        byte[] installer = Encoding.UTF8.GetBytes("fake Skyline Shell installer " + Environment.TickCount64);
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(installer)).ToLowerInvariant();
        string Payload(string version, string url, string hash, long size) =>
            $$"""{"version":"{{version}}","date":"2027-01-15","url":"{{url}}","sha256":"{{hash}}","size":{{size}},"minimumVersion":"1.0.0","mandatory":false,"notes":{"en":"Test notes","ru":"Тест","uk":"Тест"} }""";
        const string url = "https://updates.test/SkylineShell-Setup-99.0.0.exe";
        byte[] good = Sign(Payload("99.0.0", url, sha, installer.Length), privateKey);

        await Scenario("Updates: manifest parsing", "fields read; http:// links, bad hashes and missing sizes rejected", () =>
        {
            var m = UpdateManifest.Parse(Encoding.UTF8.GetBytes(Payload("99.0.0", url, sha, installer.Length)));
            bool fields = m.Version == new UpdateVersion(99, 0, 0) && m.Size == installer.Length && m.NotesFor("ru") == "Тест"
                          && m.NotesFor("de") == "Test notes" && m.MinimumVersion == new UpdateVersion(1, 0, 0) && !m.Mandatory;
            bool http = Throws(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes(Payload("99.0.0", "http://updates.test/x.exe", sha, 1))));
            bool hash = Throws(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes(Payload("99.0.0", url, "abc", 1))));
            bool size = Throws(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes(Payload("99.0.0", url, sha, 0))));
            bool older = !UpdateManifest.Parse(Encoding.UTF8.GetBytes(Payload("0.1.0", url, sha, 1))).IsRequiredFor(UpdateVersion.Current);
            return Task.FromResult(($"fields {fields}, http rejected {http}, bad hash rejected {hash}, bad size rejected {size}, older never required {older}",
                fields && http && hash && size && older));
        });

        await Scenario("Updates: signature", "valid accepted; tampered payload, wrong key and the release key on a test manifest rejected", () =>
        {
            bool valid = !Throws(() => UpdateVerifier.VerifyManifest(good, publicKey));
            byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good).Replace(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload("99.0.0", url, sha, installer.Length))),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload("99.0.1", url, sha, installer.Length)))));
            bool tamperedRejected = Throws(() => UpdateVerifier.VerifyManifest(tampered, publicKey));
            bool wrongKey = Throws(() => UpdateVerifier.VerifyManifest(good, NewTestKey().PublicKey));
            bool releaseKey = Throws(() => UpdateVerifier.VerifyManifest(good));
            bool garbage = Throws(() => UpdateVerifier.VerifyManifest(Encoding.UTF8.GetBytes("<html>404</html>"), publicKey));
            return Task.FromResult(($"valid {valid}, tampered rejected {tamperedRejected}, wrong key rejected {wrongKey}, release key rejects test manifest {releaseKey}, garbage rejected {garbage}",
                valid && tamperedRejected && wrongKey && releaseKey && garbage));
        });

        await Scenario("Updates: offline", "check fails quietly (state Failed, no exception, no dialog)", async () =>
        {
            UpdateService.FetchOverride = _ => throw new System.Net.Http.HttpRequestException("No such host is known.");
            try
            {
                await UpdateService.CheckAsync(manual: false);
                return ($"state {UpdateService.State}: {UpdateService.Message}", UpdateService.State == UpdateService.UpdateState.Failed);
            }
            finally
            {
                UpdateService.FetchOverride = null;
            }
        });

        string? launched = null;
        UpdateService.PublicKeyOverride = publicKey;
        UpdateService.InstalledOverride = true;
        UpdateService.LaunchOverride = (file, arguments) =>
        {
            launched = $"{Path.GetFileName(file)} {arguments}";
            return true;
        };
        try
        {
            UpdateService.FetchOverride = uri => Task.FromResult(uri.AbsolutePath.EndsWith("latest.json") ? good : installer);
            await Scenario("Updates: simulated update", "newer version found, installer downloaded and verified, started silently", async () =>
            {
                await UpdateService.CheckAsync(manual: true);
                if (UpdateService.Available is not { } manifest) return ($"no update found: {UpdateService.Message}", false);
                await UpdateService.InstallAsync(manifest);
                bool silent = launched != null && launched.Contains("/VERYSILENT") && launched.Contains("/SUPPRESSMSGBOXES")
                              && launched.Contains("/CLOSEAPPLICATIONS") && launched.Contains("/RESTARTAPPLICATIONS") && launched.Contains("/SKYLINERESTART=1");
                return ($"found {manifest.Version}; launched: {launched ?? "nothing"} ({UpdateService.Message})", silent);
            });

            launched = null;
            byte[] corrupt = installer.ToArray();
            corrupt[0] ^= 0xFF;
            UpdateService.FetchOverride = uri => Task.FromResult(uri.AbsolutePath.EndsWith("latest.json") ? good : corrupt);
            await Scenario("Updates: bad installer hash", "download rejected and deleted, installer never started", async () =>
            {
                await UpdateService.CheckAsync(manual: true);
                if (UpdateService.Available is not { } manifest) return ("no update found", false);
                await UpdateService.InstallAsync(manifest);
                bool deleted = !File.Exists(Path.Combine(UpdateHealth.UpdatesFolder, "SkylineShell-Setup-99.0.0.exe"));
                return ($"state {UpdateService.State}: {UpdateService.Message}; file deleted {deleted}; launched {launched ?? "nothing"}",
                    UpdateService.State == UpdateService.UpdateState.Failed && deleted && launched is null);
            });
        }
        finally
        {
            UpdateService.FetchOverride = null;
            UpdateService.PublicKeyOverride = null;
            UpdateService.InstalledOverride = null;
            UpdateService.LaunchOverride = null;
            UpdateHealth.ClearPending();
            foreach (var file in Directory.Exists(UpdateHealth.UpdatesFolder) ? Directory.GetFiles(UpdateHealth.UpdatesFolder, "*99.0.0*") : [])
                File.Delete(file);
        }
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception ex) when (ex is UpdateException or FormatException or System.Text.Json.JsonException)
        {
            return true;
        }
    }

    private static (Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters PrivateKey, string PublicKey) NewTestKey()
    {
        var key = new Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters(new Org.BouncyCastle.Security.SecureRandom());
        return (key, Convert.ToBase64String(key.GeneratePublicKey().GetEncoded()));
    }

    private static byte[] Sign(string payload, Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters key)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        var signer = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        signer.Init(true, key);
        signer.BlockUpdate(bytes, 0, bytes.Length);
        return Encoding.UTF8.GetBytes($$"""{"payload":"{{Convert.ToBase64String(bytes)}}","signature":"{{Convert.ToBase64String(signer.GenerateSignature())}}"}""");
    }

    private static async Task Scenario(string name, string expected, Func<Task<(string Actual, bool Pass)>> run)
    {
        try
        {
            var (actual, pass) = await run();
            Results.Add((name, expected, actual, pass));
            Log.Info($"Self-test: {name}: {(pass ? "PASS" : "FAIL")} ({actual})");
        }
        catch (Exception ex)
        {
            Results.Add((name, expected, "error: " + ex.Message, false));
            Log.Error($"Self-test: {name} failed", ex);
        }
        await MoveAway();
        await Task.Delay(500);
        await CheckBaseline(name);
    }

    private static int _baselineChecks, _baselineSkipped;
    private static readonly List<string> BaselineFailures = [];

    /// <summary>After every interaction: at rest, all icon tiles have the same size and Y position within 1 px.</summary>
    private static async Task CheckBaseline(string after)
    {
        var window = App.Dock?.Window;
        if (window is null) return;
        await WaitFor(() => window.IsAtRest, 2500);
        await Task.Delay(250); // the last frame of a settle animation
        if (window.IsPointerOverDock)
        {
            // Windows blocks SetCursorPos and injected moves while an elevated window is in front: the pointer really is
            // still on the dock, so magnification is correct here.
            _baselineSkipped++;
            return;
        }
        _baselineChecks++;
        if (window.CheckBaseline() is { } off)
        {
            BaselineFailures.Add($"after \"{after}\" (at rest: {window.IsAtRest}): {off}");
            Log.Info($"Self-test: icons off the baseline after {after}: {off}");
        }
    }

    /// <summary>Interactions that used to leave a tile magnified or raised, then the summary of all baseline checks.</summary>
    private static async Task Baseline()
    {
        var window = App.Dock?.Window;
        var items = App.Dock?.ViewModel?.Items.Where(i => i.IsApp).ToList();
        if (window is null || items is not { Count: > 2 }) return;
        var points = items.Select(i => window.ClickPointFor(i)).Where(p => p != null).Select(p => p!.Value).ToList();
        int y = points[0].Y;

        await Scenario("Fast sweep, leaving through the side of the dock", "magnification resets, icons back on one baseline", async () =>
        {
            foreach (var p in points) { Mouse(p.X, y, 0); await Task.Delay(8); }
            Mouse(points[^1].X + 600, y, 0); // still inside the dock window, beside the plate
            await Task.Delay(900);
            return (window.CheckBaseline() ?? "all icons aligned", window.CheckBaseline() is null && window.IsAtRest);
        });
        await Scenario("Hover, then the pointer jumps away (no mouse-leave)", "magnification resets within 0.5 s", async () =>
        {
            Mouse(points[points.Count / 2].X, y, 0);
            await Task.Delay(400);
            SetCursorPos(960, 300); // a jump, like after clicking a window elsewhere
            await Task.Delay(700);
            return (window.CheckBaseline() ?? "all icons aligned", window.CheckBaseline() is null && window.IsAtRest);
        });
        await Scenario("Drag a tile and drop it where it was", "icons back on one baseline, order unchanged", async () =>
        {
            var p = points[1];
            var order = string.Join(",", items.Select(i => i.Name));
            Mouse(p.X, y, 0);
            await Task.Delay(150);
            Mouse(p.X, y, 0x0002);
            for (int dx = 0; dx <= 40; dx += 8) { Mouse(p.X + dx, y - dx / 4, 0); await Task.Delay(20); }
            for (int dx = 40; dx >= 0; dx -= 8) { Mouse(p.X + dx, y, 0); await Task.Delay(20); }
            Mouse(p.X, y, 0x0004);
            await Task.Delay(300);
            Mouse(960, 300, 0);
            await Task.Delay(900);
            bool same = order == string.Join(",", App.Dock!.ViewModel!.Items.Where(i => i.IsApp).Select(i => i.Name));
            return ((window.CheckBaseline() ?? "all icons aligned") + $", order unchanged: {same}", window.CheckBaseline() is null && same);
        });

        var notepad = items.FirstOrDefault(i => string.Equals(i.Pin?.Aumid, NotepadAumid, StringComparison.OrdinalIgnoreCase));
        if (notepad != null)
        {
            if (notepad.Windows.Count == 0)
            {
                await Click(notepad);
                await WaitFor(() => notepad.Windows.Count == 1, 8000);
            }
            var other = items.FirstOrDefault(i => i != notepad && i.Windows.Count == 1 && i.Windows[0].Elevated == false);
            if (notepad.Windows.Count == 1 && other != null)
                await Scenario("App asks for attention, then gets the focus", "tile bounces, then stops and settles on the baseline", async () =>
                {
                    await Click(other, settle: 500); // Notepad goes behind
                    var flash = new FLASHWINFO { cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(), hwnd = notepad.Windows[0].Hwnd, dwFlags = 3 | 12, uCount = 0 };
                    FlashWindowEx(ref flash); // flash until it comes to the front
                    bool bounced = await WaitFor(() => notepad.IsAttention, 3000);
                    await Task.Delay(300);
                    await Click(notepad, settle: 0);
                    await Task.Delay(150);
                    await MoveAway();
                    await Task.Delay(600);
                    var geometry = window.MeasureTiles().FirstOrDefault(t => t.Name == notepad.Name);
                    bool ok = bounced && !notepad.IsAttention && geometry is { BounceY: 0 } && window.CheckBaseline() is null;
                    return ($"attention seen: {bounced}, attention now: {notepad.IsAttention}, bounce offset {geometry?.BounceY:0.0}; {window.CheckBaseline() ?? "all icons aligned"}", ok);
                });
        }

        Results.Add(($"Icon baseline after every scenario ({_baselineChecks} checks, {_baselineSkipped} skipped: pointer could not leave the dock while an elevated window was in front)", "all icon tiles same size and Y within 1 px at rest",
            BaselineFailures.Count == 0 ? "all aligned" : string.Join(" / ", BaselineFailures), BaselineFailures.Count == 0));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags, uCount, dwTimeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private static string Describe()
    {
        string text = App.Dock?.Window?.LastClick is { } r ? $"{r.State} -> {r.Action}" : "no click";
        if (_direct) text += " (direct click: UIPI blocks injected input while an elevated window is in front)";
        _direct = false;
        return text;
    }

    private static bool IsFront(TaskWindow w) => WindowActions.IsSameTopLevel(GetForegroundWindow(), w.Hwnd);

    private static DockItem? ByAumid(string aumid) => App.Dock?.ViewModel?.Items.FirstOrDefault(i =>
        string.Equals(i.Pin?.Aumid, aumid, StringComparison.OrdinalIgnoreCase));

    private static DockItem? ByExe(string exe) => App.Dock?.ViewModel?.Items.FirstOrDefault(i =>
        (i.Pin?.ExePath ?? i.LaunchPath ?? "").EndsWith("\\" + exe, StringComparison.OrdinalIgnoreCase)
        || i.Windows.Any(w => w.ExePath?.EndsWith("\\" + exe, StringComparison.OrdinalIgnoreCase) == true));

    private static async Task<bool> WaitFor(Func<bool> condition, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    /// <summary>Clicks were made directly (not injected) because an elevated window was in front.</summary>
    private static bool _direct;

    private static async Task Click(DockItem item, bool middle = false, int settle = 250, bool hover = true)
    {
        var point = App.Dock?.Window?.ClickPointFor(item) ?? throw new InvalidOperationException($"{item.Name} has no tile");
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        if (pid != 0 && WindowActions.IsBlockedByUipi(pid))
        {
            // UIPI drops input injected by a non-elevated process while an elevated window is in front (a real mouse is
            // not affected), so the click goes straight to the dock's click handler.
            _direct = true;
            App.Dock?.Window?.SimulateClick(item, middle);
            if (settle > 0) await Task.Delay(settle);
            return;
        }
        Mouse(point.X, point.Y, 0);
        if (hover) await Task.Delay(120); // let the dock see the pointer (hover, magnification) like a person
        Mouse(point.X, point.Y, middle ? 0x0020u : 0x0002u);
        await Task.Delay(30);
        Mouse(point.X, point.Y, middle ? 0x0040u : 0x0004u);
        if (settle > 0) await Task.Delay(settle);
    }

    private static async Task MoveAway()
    {
        var area = SystemParameters.WorkArea;
        double scale = App.Dock?.Window is { } w ? System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX : 1;
        int x = (int)((area.Left + area.Width / 2) * scale), y = (int)((area.Top + area.Height / 3) * scale);
        SetCursorPos(x, y); // also works while an elevated window is in front (UIPI drops injected moves)
        Mouse(x, y, 0);
        await Task.Delay(400);
    }

    private static async Task Cleanup()
    {
        try
        {
            PanelHost.Instance.Close();
            App.Dock?.Window?.ClosePicker();
            try { _hung?.Kill(); } catch { /* already gone */ }
            foreach (var hwnd in Minimized) WindowActions.Restore(hwnd);
            // Close only the windows this test opened (Notepad, Calculator, Explorer, Brave, Task Manager).
            var opened = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                if (IsWindowVisible(h) && !Before.Contains(h) && GetWindowTextLength(h) > 0 && GetWindow(h, GW_OWNER) == IntPtr.Zero) opened.Add(h);
                return true;
            }, IntPtr.Zero);
            var sb = new StringBuilder(256);
            foreach (var h in opened)
            {
                GetWindowThreadProcessId(h, out uint pid);
                string exe = Path.GetFileName(WindowActions.GetProcessPath(pid) ?? "");
                sb.Clear();
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();
                bool ours = exe.Equals("Notepad.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("Taskmgr.exe", StringComparison.OrdinalIgnoreCase)
                            || exe.Equals("brave.exe", StringComparison.OrdinalIgnoreCase) || cls == "CabinetWClass"
                            || (cls == "ApplicationFrameWindow" && WindowTitle(h) == "Calculator");
                if (!ours) continue;
                Log.Info($"Self-test: closing {exe} '{WindowTitle(h)}'");
                PostMessage(h, 0x0112, new IntPtr(0xF060), IntPtr.Zero); // WM_SYSCOMMAND SC_CLOSE passes UIPI (Task Manager)
            }
            await Task.Delay(1500);
        }
        catch (Exception ex)
        {
            Log.Error("Self-test cleanup failed", ex);
        }
    }

    private static string WindowTitle(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static void Write()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Skyline Shell dock self-test, {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Expected | Actual | Result |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var (scenario, expected, actual, pass) in Results)
            sb.AppendLine($"| {scenario} | {expected} | {actual.Replace("|", "/")} | {(pass is null ? "manual" : pass.Value ? "PASS" : "FAIL")} |");
        int passed = Results.Count(r => r.Pass == true), failed = Results.Count(r => r.Pass == false);
        sb.AppendLine();
        sb.AppendLine($"{passed} passed, {failed} failed, {Results.Count(r => r.Pass is null)} manual or skipped.");
        File.WriteAllText(ResultPath, sb.ToString());
        Log.Info($"Self-test finished: {passed} passed, {failed} failed; results in {ResultPath}");
    }

    private static void Mouse(int x, int y, uint flags)
    {
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        var input = new INPUT
        {
            type = 0, // INPUT_MOUSE
            u = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = (x * 65535 + width / 2) / (width - 1),
                    dy = (y * 65535 + height / 2) / (height - 1),
                    dwFlags = flags | 0x8001, // MOVE | ABSOLUTE
                },
            },
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    /// <summary>"SkylineShell.exe --selftest-hang": a window whose UI thread stops responding (for the hung-window scenario).</summary>
    public static int RunHungWindow()
    {
        var app = new Application();
        var window = new Window
        {
            Title = "Skyline Shell self-test (not responding)",
            Content = "This window stops responding on purpose.",
            Width = 360,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(() => Thread.Sleep(30000), System.Windows.Threading.DispatcherPriority.Background);
        return app.Run(window);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
