using System.Diagnostics;
using SkylineShell.Interop;

namespace SkylineShell.Services;

/// <summary>Shell launches and power actions used by the system menu and quick-launch items.</summary>
internal static class SystemActions
{
    public static void Open(string target, string? arguments = null)
    {
        try
        {
            // Through Explorer when Skyline Shell runs as administrator, so launched apps never inherit its rights.
            ShellLauncher.Open(Environment.ExpandEnvironmentVariables(target), arguments);
        }
        catch (Exception ex)
        {
            Log.Error($"Launching '{target}' failed", ex);
        }
    }

    public static void OpenSettings(string page = "") => Open("ms-settings:" + page);

    public static void TaskManager() => Open("taskmgr.exe");

    public static void Lock() => NativeMethods.LockWorkStation();

    public static void Sleep() => NativeMethods.SetSuspendState(false, false, false);

    public static void Restart() => RunHidden("shutdown.exe", "/r /t 0");

    public static void ShutDown() => RunHidden("shutdown.exe", "/s /t 0");

    private static void RunHidden(string file, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments) { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Running '{file} {arguments}' failed", ex);
        }
    }
}
