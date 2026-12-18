using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// "Run Skyline Shell as administrator": a Task Scheduler task with the highest privileges starts Skyline Shell at login (and on
/// demand) without a UAC prompt each time. Creating and deleting the task needs one UAC prompt. While it is on, the
/// Run-key autostart is removed so Skyline Shell does not start twice.
/// Trade-offs (also in Preferences and the README): Windows blocks drag and drop from normal apps into an elevated
/// Skyline Shell, and a fault in Skyline Shell would run with administrator rights. Apps Skyline Shell launches are started through
/// Explorer (<see cref="ShellLauncher"/>), so they never inherit those rights.
/// </summary>
internal static class AdminService
{
    public const string TaskName = "Skyline Shell (administrator)";
    public const string FromTaskArgument = "--from-task";

    private static string ExecutablePath => Environment.ProcessPath ?? throw new InvalidOperationException("Unknown process path");

    /// <summary>The scheduled task exists (reading it needs no elevation).</summary>
    public static bool IsTaskRegistered => RunSchtasks($"/Query /TN \"{TaskName}\"", elevated: false) == 0;

    /// <summary>Creates the task (one UAC prompt). Returns false when the user declined or it failed.</summary>
    public static bool Register()
    {
        string xml = Path.Combine(Path.GetTempPath(), "SkylineShell-admin-task.xml");
        try
        {
            File.WriteAllText(xml, TaskXml(), System.Text.Encoding.Unicode);
            int code = RunSchtasks($"/Create /F /TN \"{TaskName}\" /XML \"{xml}\"", elevated: true);
            Log.Info($"Run as administrator: creating the task returned {code}");
            if (code != 0) return false;
            SetRunKey(false); // the task starts Skyline Shell at login now
            return true;
        }
        finally
        {
            try { File.Delete(xml); } catch { /* temp file */ }
        }
    }

    /// <summary>Deletes the task (one UAC prompt) and gives autostart back to the Run key if it was on.</summary>
    public static bool Unregister(bool autostart)
    {
        int code = RunSchtasks($"/Delete /F /TN \"{TaskName}\"", elevated: true);
        Log.Info($"Run as administrator: deleting the task returned {code}");
        if (code != 0 && IsTaskRegistered) return false;
        if (autostart) SetRunKey(true);
        return true;
    }

    /// <summary>Starts the elevated Skyline Shell through the task (no UAC prompt); the caller then quits.</summary>
    public static bool StartElevatedNow() => RunSchtasks($"/Run /TN \"{TaskName}\"", elevated: false) == 0;

    /// <summary>The task definition: at this user's logon, interactive, highest privileges, no time limit.</summary>
    internal static string TaskXml()
    {
        string user = SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        string exe = SecurityElement.Escape(ExecutablePath);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts Skyline Shell as administrator at login (Skyline Shell Preferences: Run Skyline Shell as administrator).</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{exe}</Command><Arguments>{FromTaskArgument}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    private static void SetRunKey(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) key.SetValue("SkylineShell", $"\"{ExecutablePath}\"");
            else key.DeleteValue("SkylineShell", throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Changing the Run key failed", ex);
        }
    }

    /// <summary>Runs schtasks.exe hidden; elevated: through a UAC prompt. Returns the exit code (1223 = declined).</summary>
    private static int RunSchtasks(string arguments, bool elevated)
    {
        try
        {
            var info = new ProcessStartInfo("schtasks.exe", arguments) { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true };
            if (elevated)
            {
                info.UseShellExecute = true;
                info.Verb = "runas";
            }
            else
            {
                info.UseShellExecute = false;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
            }
            using var process = Process.Start(info);
            if (process is null) return -1;
            if (!elevated)
            {
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
            }
            return process.WaitForExit(30000) ? process.ExitCode : -1;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("Run as administrator: the UAC prompt was declined");
            return 1223;
        }
        catch (Exception ex)
        {
            Log.Error($"schtasks {arguments} failed", ex);
            return -1;
        }
    }
}
