using System.Runtime.CompilerServices;
using SkylineShell.Services;

namespace SkylineShell;

/// <summary>Entry point. The tray watchdog mode returns before any WPF type is loaded.</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--tray-watchdog" && int.TryParse(args[1], out int pid))
            return TrayWatchdog.Run(pid);
        if (args.Contains("--restore-taskbar"))
            return RestoreTaskbar();
        if (args.Contains("--restore-cursors"))
            return RestoreCursors();
        if (args.Contains("--restore-all"))
            return RestoreAll();
        if (args.Contains("--selftest-hang"))
            return RunHungWindow();
        if (!args.Contains("--quit") && !args.Contains("--selftest"))
            LegacyMigration.Run(); // first start after the rename from MacBar: settings, autostart, a running old copy
        return RunApp();
    }

    /// <summary>
    /// "SkylineShell.exe --restore-taskbar": always brings the normal Windows taskbar back. A running Skyline Shell is told to stop
    /// replacing it first (so it does not hide it again), then the taskbar is restored from here as well.
    /// </summary>
    private static int RestoreTaskbar()
    {
        Interop.NativeMethods.PostMessage(Interop.NativeMethods.HWND_BROADCAST,
            Interop.NativeMethods.RegisterWindowMessage("SkylineShell.RestoreTaskbar"), IntPtr.Zero, IntPtr.Zero);
        Thread.Sleep(700);
        TaskbarService.RestoreNow();
        return 0;
    }

    /// <summary>
    /// "SkylineShell.exe --restore-cursors": turns "Use macOS cursors" off in a running Skyline Shell and writes the user's own cursor
    /// scheme back (also when Skyline Shell is not running).
    /// </summary>
    private static int RestoreCursors()
    {
        Interop.NativeMethods.PostMessage(Interop.NativeMethods.HWND_BROADCAST,
            Interop.NativeMethods.RegisterWindowMessage("SkylineShell.RestoreCursors"), IntPtr.Zero, IntPtr.Zero);
        Thread.Sleep(700);
        CursorService.RestoreNow();
        return 0;
    }

    /// <summary>
    /// "SkylineShell.exe --restore-all": the classic Windows look, whatever state Skyline Shell is in. A running Skyline Shell restores
    /// everything and quits (as "Restore classic Windows look and quit" does). Then, from here, for a Skyline Shell that was
    /// killed: the taskbar and the cursors are restored, apps are asked to put their tray icons back into explorer
    /// (TaskbarCreated), and the autostart entry is removed.
    /// </summary>
    private static int RestoreAll()
    {
        Interop.NativeMethods.PostMessage(Interop.NativeMethods.HWND_BROADCAST,
            Interop.NativeMethods.RegisterWindowMessage("SkylineShell.RestoreAll"), IntPtr.Zero, IntPtr.Zero);
        var deadline = DateTime.UtcNow.AddSeconds(8);
        int self = Environment.ProcessId;
        while (DateTime.UtcNow < deadline && System.Diagnostics.Process.GetProcessesByName("SkylineShell").Any(p => p.Id != self && !IsWatchdog(p)))
            Thread.Sleep(200);
        TaskbarService.RestoreNow();
        CursorService.RestoreNow();
        NotificationBannerSettings.RestoreNow();
        Interop.Tray.SendNotifyMessage(Interop.NativeMethods.HWND_BROADCAST,
            Interop.NativeMethods.RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
        AutostartService.SetEnabled(false);
        return 0;
    }

    private static bool IsWatchdog(System.Diagnostics.Process process)
    {
        try
        {
            // The watchdog has no windows and exits by itself right after Skyline Shell.
            return process.MainWindowHandle == IntPtr.Zero && process.WorkingSet64 < 20 * 1024 * 1024;
        }
        catch
        {
            return true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunHungWindow() => Views.SelfTest.RunHungWindow();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
