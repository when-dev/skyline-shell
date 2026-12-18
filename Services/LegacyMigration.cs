using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// Moves a user over from MacBar, the app's former name, on the first start of Skyline Shell: a running MacBar.exe is
/// asked to quit (so it hands back the taskbar, tray icons and cursors), its data folders are copied to the new ones,
/// and the old autostart entry is replaced. Runs before anything writes to %APPDATA%\SkylineShell (the log included);
/// every step is skipped when there is nothing to move, so later starts cost a registry read and two folder checks.
/// The strings "MacBar" here are the old names on purpose.
/// </summary>
internal static class LegacyMigration
{
    private const string OldName = "MacBar";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Run()
    {
        var notes = new List<string>();
        try
        {
            StopOldApp(notes);
            CopyFolder(Environment.SpecialFolder.ApplicationData, notes, rewriteSettings: true);
            CopyFolder(Environment.SpecialFolder.LocalApplicationData, notes, rewriteSettings: false);
            MoveAutostart(notes);
            RemoveOldAdminTask(notes);
        }
        catch (Exception ex)
        {
            notes.Add($"Migration from {OldName} stopped early: {ex.Message}");
        }
        foreach (string note in notes) Log.Info(note);
    }

    /// <summary>A running MacBar would fight over the taskbar and the tray: ask it to quit, end it if it does not.</summary>
    private static void StopOldApp(List<string> notes)
    {
        var running = Process.GetProcessesByName(OldName);
        if (running.Length == 0) return;
        string? exe = running.Select(Path).FirstOrDefault(p => p != null);
        if (exe != null)
        {
            using var quit = Process.Start(new ProcessStartInfo(exe, "--quit") { UseShellExecute = false, CreateNoWindow = true });
            quit?.WaitForExit(5000);
        }
        if (!WaitForExit(TimeSpan.FromSeconds(10)))
        {
            // Not answering: end the main process; its watchdog then gives the taskbar, tray and cursors back and exits.
            foreach (var p in Process.GetProcessesByName(OldName).Where(p => !IsWatchdog(p))) TryKill(p);
            if (!WaitForExit(TimeSpan.FromSeconds(6)))
                foreach (var p in Process.GetProcessesByName(OldName)) TryKill(p);
            TaskbarService.RestoreNow();
        }
        notes.Add($"Migration: the running {OldName} was closed");
    }

    private static bool WaitForExit(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (Process.GetProcessesByName(OldName).Length > 0)
        {
            if (DateTime.UtcNow > deadline) return false;
            Thread.Sleep(250);
        }
        return true;
    }

    private static string? Path(Process p)
    {
        try
        {
            return p.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsWatchdog(Process p)
    {
        try
        {
            return p.MainWindowHandle == IntPtr.Zero && p.WorkingSet64 < 20 * 1024 * 1024;
        }
        catch
        {
            return true;
        }
    }

    private static void TryKill(Process p)
    {
        try
        {
            p.Kill();
        }
        catch
        {
            // already gone
        }
    }

    /// <summary>%APPDATA%\MacBar → %APPDATA%\SkylineShell (and the same under %LOCALAPPDATA%), once, when the new one does not exist.</summary>
    private static void CopyFolder(Environment.SpecialFolder root, List<string> notes, bool rewriteSettings)
    {
        string baseDir = Environment.GetFolderPath(root);
        string from = System.IO.Path.Combine(baseDir, OldName);
        string to = System.IO.Path.Combine(baseDir, "SkylineShell");
        if (!Directory.Exists(from) || Directory.Exists(to)) return;
        foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(from, to));
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            if (System.IO.Path.GetFileName(file).StartsWith("log", StringComparison.OrdinalIgnoreCase)) continue; // a fresh log
            File.Copy(file, file.Replace(from, to));
        }
        if (rewriteSettings)
        {
            // Pins dropped on the dock and cached tray icons live under the old folders: point them at the copies.
            string settings = System.IO.Path.Combine(to, "settings.json");
            if (File.Exists(settings))
            {
                string json = File.ReadAllText(settings);
                string updated = json.Replace(@"\\Local\\" + OldName + @"\\", @"\\Local\\SkylineShell\\")
                                     .Replace(@"\\Roaming\\" + OldName + @"\\", @"\\Roaming\\SkylineShell\\");
                if (updated != json) File.WriteAllText(settings, updated);
            }
        }
        notes.Add($"Migration: copied {from} to {to}");
    }

    /// <summary>The old "MacBar" Run value starts the old exe: replace it with Skyline Shell's own entry.</summary>
    private static void MoveAutostart(List<string> notes)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(OldName) is null) return;
        key.DeleteValue(OldName, throwOnMissingValue: false);
        AutostartService.SetEnabled(true);
        notes.Add("Migration: autostart moved from MacBar to Skyline Shell");
    }

    /// <summary>"Run as administrator" used a scheduled task named after the app; deleting it may need elevation.</summary>
    private static void RemoveOldAdminTask(List<string> notes)
    {
        const string oldTask = OldName + " (administrator)";
        using var query = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{oldTask}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        });
        query?.WaitForExit(5000);
        if (query is null || query.ExitCode != 0) return;
        using var delete = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{oldTask}\" /F")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        });
        delete?.WaitForExit(5000);
        notes.Add(delete?.ExitCode == 0
            ? "Migration: removed the old administrator task"
            : $"Migration: the old task \"{oldTask}\" could not be removed without administrator rights");
    }
}
