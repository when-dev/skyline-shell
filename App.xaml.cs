using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using SkylineShell.Views;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell;

public partial class App : Application
{
    private const int SPI_SETWORKAREA = 0x002F;

    private static Mutex? _instanceMutex;
    private static int _dispatcherErrors;
    private static DateTime _dispatcherErrorWindow = DateTime.UtcNow;

    private readonly uint _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    private readonly uint _showPreferencesMessage = RegisterWindowMessage("SkylineShell.ShowPreferences");
    private readonly uint _quitMessage = RegisterWindowMessage("SkylineShell.Quit");
    private readonly uint _trayTestMessage = RegisterWindowMessage("SkylineShell.TrayTest");
    private readonly uint _restoreTaskbarMessage = RegisterWindowMessage("SkylineShell.RestoreTaskbar");
    private readonly uint _restoreCursorsMessage = RegisterWindowMessage("SkylineShell.RestoreCursors");
    private readonly uint _restoreAllMessage = RegisterWindowMessage("SkylineShell.RestoreAll");
    private readonly uint _dockCheckMessage = RegisterWindowMessage("SkylineShell.DockCheck");
    private HwndSource? _messageWindow;
    private BarManager? _bars;
    private DockHost? _dock;
    private bool _cleanedUp;

    internal static SettingsService Settings { get; } = new();
    internal static ThemeService Theme { get; } = new();
    internal static ActiveWindowService ActiveWindow { get; } = new();
    internal static BatteryService Battery { get; } = new();
    internal static AudioService Audio { get; private set; } = null!;
    internal static WifiService Wifi { get; private set; } = null!;
    internal static BrightnessService Brightness { get; private set; } = null!;
    internal static KeyboardLayoutService KeyboardLayout { get; private set; } = null!;
    internal static TrayHostService TrayHost { get; private set; } = null!;
    internal static NotificationService? Notifications { get; private set; }
    internal static BarViewModel Bar { get; private set; } = null!;
    internal static WindowGuardService? WindowGuard { get; private set; }
    internal static TaskbarService? Taskbar { get; private set; }

    internal static IntPtr MessageWindowHandle { get; private set; }

    private static App Instance => (App)Current;

    /// <summary>The dock, while it is on (the self-test drives it).</summary>
    internal static DockHost? Dock => Instance._dock;

    /// <summary>The menu bars (the self-test clicks quick-launch items on them).</summary>
    internal static BarManager? Bars => Instance._bars;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(true, @"Local\SkylineShell.SingleInstance", out bool isFirst);
        if (!isFirst && e.Args.Contains(AdminService.FromTaskArgument))
        {
            // Started by the administrator task ("Restart as administrator"): the old instance is quitting; wait for it.
            try
            {
                isFirst = _instanceMutex.WaitOne(TimeSpan.FromSeconds(15));
            }
            catch (AbandonedMutexException)
            {
                isFirst = true;
            }
        }
        if (e.Args.Contains("--quit"))
        {
            // "SkylineShell.exe --quit": ask the running instance to quit cleanly (tray icons are handed back).
            PostMessage(HWND_BROADCAST, RegisterWindowMessage("SkylineShell.Quit"), IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }
        bool selfTest = e.Args.Contains("--selftest");
        if (!isFirst && selfTest)
        {
            System.IO.File.WriteAllText(SelfTest.ResultPath, "Skyline Shell is running: quit it before running --selftest." + Environment.NewLine);
            Shutdown(2);
            return;
        }
        if (!isFirst)
        {
            // Already running: ask the running instance to show Preferences, then leave.
            PostMessage(HWND_BROADCAST, RegisterWindowMessage("SkylineShell.ShowPreferences"), IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        _ownsSession = true; // from here on this process is Skyline Shell; a second launch above only hands over and leaves
        if (!selfTest && !UpdateHealth.OnStartup())
        {
            // A just-installed update failed to start twice: the classic look is back; do not try a third time.
            Shutdown(1);
            return;
        }
        InstallCrashHandlers();
        base.OnStartup(e);

        if (Environment.GetEnvironmentVariable("SKYLINESHELL_RENDER") == "software")
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        Settings.Load();
        if (selfTest)
        {
            Settings.ReadOnly = true; // the test never changes the saved settings
            SelfTest.PrepareSettings(Settings.Current);
            Settings.Current.UseMacCursors = false;
        }
        if (!Settings.Current.ShellEnabled && !selfTest)
        {
            // Starting Skyline Shell is the way back after "Enable Skyline Shell" was switched off: the modules return as they were.
            Log.Info("Skyline Shell was switched off; starting it switches it on again");
            Settings.Current.ShellEnabled = true;
            Settings.Save();
        }
        if (NotificationBannerSettings.HasPendingRestore)
        {
            Log.Info("Windows notification banners were left off by a previous run; restoring them first");
            NotificationBannerSettings.RestoreNow();
        }
        if (CursorService.HasPendingRestore)
        {
            Log.Info("Cursors were left applied by a previous run; restoring the user's scheme first");
            CursorService.RestoreNow();
        }
        ApplyCursors();
        Log.DebugFromSettings = string.Equals(Settings.Current.LogLevel, "Debug", StringComparison.OrdinalIgnoreCase);
        Theme.Apply(Settings.Current);
        CreateMessageWindow();

        ActiveWindow.Start();
        KeyboardLayout = new KeyboardLayoutService(Dispatcher);
        KeyboardLayout.Start();
        WinHotkeys.Pressed = OnWinHotkey;
        Audio = new AudioService(Dispatcher);
        Audio.Start();
        Wifi = new WifiService(Dispatcher);
        Wifi.Start();
        Battery.Start(MessageWindowHandle);
        Brightness = new BrightnessService(Dispatcher);
        Brightness.DetectAsync();

        TrayHost = new TrayHostService(Dispatcher);
        AppBarService.CallScope = TrayHost.RunWithExplorerTray;
        Bar = new BarViewModel();
        _bars = new BarManager(Bar);
        _bars.Refresh();
        // After the bars registered their AppBars directly with explorer.
        if (Modules.TrayHosting) TrayHost.Start();
        Taskbar = new TaskbarService(Dispatcher);
        if (TaskbarService.HasPendingRestore && !Modules.Dock)
        {
            Log.Info("Taskbar was left hidden by a previous run; restoring it");
            Taskbar.Restore();
        }
        ApplyDock();
        WindowGuard = new WindowGuardService(Dispatcher, device => _bars?.BarBottomFor(device));
        _bars.Verified += () => WindowGuard.Sweep();
        ApplyWindowGuard();
        ApplyHotkeys();
        ApplyExtras();
        Notifications = new NotificationService(Dispatcher);
        Notifications.Arrived += NotificationBanners.Show;
        ApplyNotifications();

        Settings.Changed += OnSettingsChanged;
        Log.Info($"Started (v{typeof(App).Assembly.GetName().Version}, render tier {RenderCapability.Tier >> 16})");
        MemoryTrimmer.Schedule(4000);
        if (selfTest) Dispatcher.BeginInvoke(SelfTest.Run, DispatcherPriority.ApplicationIdle);
        else
        {
            UpdateService.Start(); // first check after about a minute, then daily
            // Running for 30 s counts as a successful start of a just-installed update.
            var healthy = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            healthy.Tick += (_, _) =>
            {
                healthy.Stop();
                UpdateHealth.MarkHealthy();
            };
            healthy.Start();
        }

        // Diagnostic: verifies that a fatal crash still releases the AppBar reservation.
        if (Environment.GetEnvironmentVariable("SKYLINESHELL_CRASHTEST") == "1")
            new Thread(() => { Thread.Sleep(8000); throw new InvalidOperationException("SKYLINESHELL_CRASHTEST"); }) { IsBackground = true }.Start();
    }

    private static PreferencesWindow? _preferences;

    internal static void ShowPreferences() => ShowPreferences(null);

    /// <summary>Opens Preferences (General, MenuBar, Tray or QuickLaunch page).</summary>
    /// <summary>
    /// Opens Preferences (General, MenuBar, Tray or QuickLaunch page). There is only ever one window: while it is open
    /// it is a normal app window (Skyline Shell icon in the dock, Alt+Tab, running dot); opening it again restores and focuses it.
    /// </summary>
    internal static void ShowPreferences(string? page)
    {
        if (_preferences is null)
        {
            _preferences = new PreferencesWindow();
            _preferences.SourceInitialized += (_, _) => PreferencesHandle = new WindowInteropHelper(_preferences).Handle;
            _preferences.Closed += (_, _) =>
            {
                _preferences = null;
                PreferencesHandle = IntPtr.Zero;
                MemoryTrimmer.Schedule();
            };
            _preferences.Show();
        }
        if (page != null) _preferences.ShowPage(page);
        if (_preferences.WindowState == WindowState.Minimized) _preferences.WindowState = WindowState.Normal;
        _preferences.Activate();
        if (PreferencesHandle != IntPtr.Zero) LaunchService.ForceForeground(PreferencesHandle);
    }

    /// <summary>The open Preferences window, or zero. The dock and Alt+Tab treat it as an app window.</summary>
    internal static IntPtr PreferencesHandle { get; private set; }

    internal static void Quit() => Instance.Shutdown();

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup();
        base.OnExit(e);
    }

    /// <summary>
    /// Set once this process is the running Skyline Shell. A second launch (it only asks the running one to show Preferences)
    /// must not run the quit cleanup: it would restore the cursors and the taskbar behind the running Skyline Shell's back.
    /// </summary>
    private bool _ownsSession;

    private void Cleanup()
    {
        if (_cleanedUp || !_ownsSession) return;
        _cleanedUp = true;
        try
        {
            PanelHost.Instance.Close();
            try { _dock?.Stop(); } catch (Exception ex) { Log.Error("Stopping the dock failed", ex); }
            RestoreTaskbarSafely(); // the native taskbar comes back first, whatever fails later
            CursorService.RestoreNow();
            KeepAwakeService.Stop();
            ClipboardHistory.Stop();
            Notifications?.Stop();
            NotificationBannerSettings.RestoreNow();
            TrayHost?.Stop(); // hand the icons back before anything else
            _bars?.CloseAll();
            Bar?.Dispose();
            WindowGuard?.Dispose();
            KeyboardLayout?.Dispose();
            ActiveWindow.Dispose();
            Audio?.Dispose();
            Wifi?.Dispose();
            Battery.Dispose();
            _messageWindow?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Cleanup failed", ex);
        }
        finally
        {
            AppBarService.RemoveAll();
        }
    }

    private static void RestoreTaskbarSafely()
    {
        try
        {
            Taskbar?.Restore();
        }
        catch (Exception ex)
        {
            Log.Error("Restoring the taskbar failed", ex);
            try { TaskbarService.RestoreNow(); } catch { /* the watchdog and --restore-taskbar remain */ }
        }
    }

    private void OnSettingsChanged()
    {
        Log.DebugFromSettings = string.Equals(Settings.Current.LogLevel, "Debug", StringComparison.OrdinalIgnoreCase);
        Theme.Apply(Settings.Current);
        ApplyModules();
    }

    /// <summary>
    /// Applies every module's effective state (master switch and module switches) live. Order when turning off: the tray
    /// goes back to explorer while the bar still exists, then the bar releases its work area.
    /// </summary>
    private void ApplyModules()
    {
        if (!Modules.TrayHosting && TrayHost.IsHosting) TrayHost.Stop();
        _bars?.Refresh();
        if (Modules.TrayHosting && !TrayHost.IsHosting) TrayHost.Start();
        ApplyWindowGuard();
        ApplyDock();
        ApplyCursors();
        ApplyHotkeys();
        ApplyExtras();
        ApplyNotifications();
    }

    /// <summary>macOS-style notifications (a module of their own; the master switch turns them off too).</summary>
    private static void ApplyNotifications()
    {
        if (Notifications is null) return;
        if (Modules.Notifications && !Notifications.IsRunning)
        {
            TrayWatchdog.EnsureStarted(); // gives Windows its banners back if Skyline Shell is killed
            Notifications.Start();
        }
        else if (!Modules.Notifications && Notifications.IsRunning)
        {
            Notifications.Stop();
            NotificationBanners.CloseAll();
        }
    }

    /// <summary>Clipboard history (only while its tile is shown) and Keep Awake follow the master switch.</summary>
    private static void ApplyExtras()
    {
        bool clipboard = Modules.Enabled && ControlCenterTileCatalog.Shown.Contains("clipboard");
        if (clipboard) ClipboardHistory.Start(MessageWindowHandle);
        else ClipboardHistory.Stop();
        if (!Modules.Enabled) KeepAwakeService.Stop();
    }

    /// <summary>Win+A / Win+N interception and the keyboard hook itself (stopped when nothing needs it).</summary>
    private static void ApplyHotkeys()
    {
        WinHotkeys.WinA = Modules.WinA;
        WinHotkeys.WinN = Modules.WinN;
        KeyboardLayout?.SetHookEnabled(Modules.KeyboardHook);
    }

    private void OnWinHotkey(char key)
    {
        Log.Info($"Win+{key}: {(key == 'A' ? "Control Center" : "calendar")}");
        if (key == 'A') _bars?.ToggleControlCenter();
        else _bars?.ToggleClock();
    }

    /// <summary>
    /// "Restore classic Windows look and quit" (and --restore-all): removes autostart, then quits. Quitting undoes everything
    /// else in order: the dock stops and the taskbar comes back with its own auto-hide state, the cursors are restored,
    /// tray icons return to explorer, the bars release their work area, the window guard and the keyboard hook stop, and
    /// the watchdog exits with Skyline Shell. The module switches are kept, so starting Skyline Shell again brings it all back.
    /// </summary>
    internal static void RestoreClassicAndQuit()
    {
        Log.Info("Restoring the classic Windows look and quitting");
        AutostartService.SetEnabled(false);
        if (Settings.Current.RunAsAdmin && AdminService.IsTaskRegistered)
            AdminService.Unregister(autostart: false); // one UAC prompt: the elevated autostart task is removed too
        Quit();
    }

    /// <summary>"Use macOS cursors": applied while Skyline Shell runs; turning it off writes the user's scheme back at once.</summary>
    private static void ApplyCursors()
    {
        if (Modules.Cursors && !CursorService.IsApplied && CursorService.Available)
        {
            TrayWatchdog.EnsureStarted(); // restores the cursors if Skyline Shell is killed
            CursorService.Apply();
        }
        else if (!Modules.Cursors && (CursorService.IsApplied || CursorService.HasPendingRestore))
            CursorService.RestoreNow();
    }

    /// <summary>The dock replaces the native taskbar; turning it off brings the taskbar back immediately.</summary>
    private static void ApplyDock()
    {
        if (Taskbar is null) return;
        var app = Instance;
        try
        {
            if (Modules.Dock)
            {
                // Hide the taskbar first so the dock's reservation is the only one at the bottom.
                Taskbar.Hide();
                app._dock ??= new DockHost(app.Dispatcher);
                app._dock.Start();
            }
            else
            {
                app._dock?.Stop();
                if (Taskbar.IsHidden || TaskbarService.HasPendingRestore) Taskbar.Restore();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Switching the taskbar failed; restoring it", ex);
            TaskbarService.RestoreNow(AppBarService.CallScope);
        }
    }

    private static void ApplyWindowGuard()
    {
        if (WindowGuard is null) return;
        WindowGuard.SetExclusions(Settings.Current.KeepBelowBarExclusions);
        if (Modules.WindowGuard) WindowGuard.Start();
        else WindowGuard.Stop();
    }

    /// <summary>Re-checks (and repairs) the bars' work area reservation now.</summary>
    internal static void VerifyBars() => Instance._bars?.VerifyNow();

    /// <summary>
    /// Hidden top-level window that receives broadcasts (TaskbarCreated, display, power, time, theme).
    /// It must not be message-only: those windows do not receive broadcasts.
    /// </summary>
    private void CreateMessageWindow()
    {
        var parameters = new HwndSourceParameters("SkylineShellMessages")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = 0x00000080,         // WS_EX_TOOLWINDOW
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(MessageHook);
        MessageWindowHandle = _messageWindow.Handle;
    }

    private IntPtr MessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        try
        {
            if (msg is WM_SETTINGCHANGE or WM_POWERBROADCAST or WM_DISPLAYCHANGE or WM_TIMECHANGE)
                Log.Trace($"Message 0x{msg:X} wParam=0x{wParam:X}");
            if (msg == _taskbarCreatedMessage)
            {
                if (TrayHost?.OnTaskbarCreated() == true) return IntPtr.Zero; // our own broadcast
                Log.Info("Explorer restarted, re-registering AppBars");
                _bars?.OnTaskbarCreated();
                Taskbar?.OnTaskbarCreated();
                _dock?.OnTaskbarCreated();
                return IntPtr.Zero;
            }
            if (msg == _trayTestMessage && Log.TraceEnabled)
            {
                // Diagnostic (trace builds only): click tray icon #lParam with button wParam (0 left, 1 right).
                int index = (int)lParam, button = (int)wParam;
                if (button == 9)
                {
                    for (int i = 0; i < TrayHost.Icons.Count; i++)
                        Log.Trace($"Tray icon #{i}: {TrayHost.Icons[i].ExeName} uid={TrayHost.Icons[i].SettingsKey} v{TrayHost.Icons[i].Version} hidden={TrayHost.Icons[i].Hidden} tip='{TrayHost.Icons[i].DisplayName}'");
                    return IntPtr.Zero;
                }
                if (index >= 0 && index < TrayHost.Icons.Count)
                {
                    var icon = TrayHost.Icons[index];
                    Log.Trace($"Tray test click {button} on {icon.ExeName} v{icon.Version}");
                    TrayHost.Click(icon, button, doubleClick: false);
                }
                return IntPtr.Zero;
            }
            if (msg == _restoreTaskbarMessage)
            {
                Log.Info("--restore-taskbar: turning the dock off and restoring the taskbar");
                Settings.Update(s => s.DockEnabled = false); // ApplyDock stops the dock
                RestoreTaskbarSafely();
                return IntPtr.Zero;
            }
            if (msg == _dockCheckMessage && Log.TraceEnabled)
            {
                // Diagnostic (debug log only): every dock icon's drawn geometry, and whether they share one baseline.
                if (_dock?.Window is { } dockWindow)
                {
                    Log.Trace($"Dock check (at rest: {dockWindow.IsAtRest}): {dockWindow.CheckBaseline() ?? "all icons aligned"}");
                    Log.Trace("Dock geometry: " + string.Join(", ", dockWindow.MeasureTiles().Select(t => $"{t.Name} y{t.Top:0.0}-{t.Bottom:0.0} s{t.Scale:0.00} b{t.BounceY:0.0}")));
                }
                return IntPtr.Zero;
            }
            if (msg == _restoreAllMessage)
            {
                Log.Info("--restore-all received");
                RestoreClassicAndQuit();
                return IntPtr.Zero;
            }
            if (msg == _restoreCursorsMessage)
            {
                Log.Info("--restore-cursors: turning macOS cursors off");
                Settings.Update(s => s.UseMacCursors = false); // ApplyCursors restores the user's scheme
                CursorService.RestoreNow();
                return IntPtr.Zero;
            }
            if (msg == _quitMessage)
            {
                Quit();
                return IntPtr.Zero;
            }
            if (msg == _showPreferencesMessage)
            {
                ShowPreferences();
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case ClipboardHistory.WM_CLIPBOARDUPDATE:
                    ClipboardHistory.OnClipboardUpdate();
                    break;
                case WM_DISPLAYCHANGE:
                    _bars?.ScheduleRefresh();
                    Dispatcher.BeginInvoke(() => _dock?.OnDisplayChanged(), DispatcherPriority.Background);
                    break;
                case WM_SETTINGCHANGE:
                    OnSettingChange(wParam, lParam);
                    break;
                case WM_TIMECHANGE:
                    TimeZoneInfo.ClearCachedData();
                    Bar.UpdateClock();
                    break;
                case WM_POWERBROADCAST:
                    OnPowerBroadcast(wParam);
                    break;
                case WM_ENDSESSION when wParam != IntPtr.Zero:
                    Cleanup();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Handling message 0x{msg:X} failed", ex);
        }
        return IntPtr.Zero;
    }

    private void OnSettingChange(IntPtr wParam, IntPtr lParam)
    {
        if (wParam == SPI_SETWORKAREA)
        {
            // Our own AppBar changes trigger this too; the check only acts when a bar lost its reservation.
            _bars?.ScheduleVerify();
            return;
        }
        string? area = lParam != IntPtr.Zero ? Marshal.PtrToStringUni(lParam) : null;
        switch (area)
        {
            case "ImmersiveColorSet":
                Theme.Apply(Settings.Current);
                break;
            case "intl":
                Bar.UpdateClock();
                break;
        }
    }

    private void OnPowerBroadcast(IntPtr wParam)
    {
        int eventType = (int)wParam;
        Battery.OnPowerBroadcast(eventType);
        if (eventType == PBT_APMRESUMEAUTOMATIC)
        {
            Bar.UpdateClock();
            Wifi.Refresh();
            _bars?.ScheduleRefresh();
            _dock?.OnDisplayChanged();
        }
    }

    private void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Fatal unhandled exception", args.ExceptionObject as Exception);
            RestoreTaskbarSafely();
            CursorService.RestoreNow();
            NotificationBannerSettings.RestoreNow();
            // While hosting the tray our own Shell_TrayWnd would receive this; explorer drops dead AppBars itself
            // and the watchdog gives the tray icons back.
            if (TrayHost is not { IsHosting: true }) AppBarService.RemoveAll();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            RestoreTaskbarSafely();
            CursorService.RestoreNow();
            if ((Current as App)?._ownsSession == true) NotificationBannerSettings.RestoreNow(); // Current is null in --quit and other helper runs
            AppBarService.RemoveAll();
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Log.Error("Unhandled UI exception", args.Exception);
        // Survive isolated UI errors, but bail out cleanly if they repeat in a burst.
        if (DateTime.UtcNow - _dispatcherErrorWindow > TimeSpan.FromSeconds(10))
        {
            _dispatcherErrorWindow = DateTime.UtcNow;
            _dispatcherErrors = 0;
        }
        if (++_dispatcherErrors > 10)
        {
            Log.Info("Too many UI errors, shutting down");
            Cleanup();
            Shutdown(1);
        }
        args.Handled = true;
    }
}
