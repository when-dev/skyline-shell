using System.IO;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// While Skyline Shell shows notifications itself, Windows' own banners are turned off per app (HKCU\…\Notifications\Settings\
/// &lt;AUMID&gt;, ShowBanner = 0), so nothing appears twice. The notifications still reach the notification centre, where
/// Skyline Shell reads them. The previous values are saved to a backup file first and written back when the feature is turned
/// off, when Skyline Shell quits, by the watchdog if Skyline Shell is killed, at the next start after a crash, and by --restore-all.
/// The backup file existing means "banners still taken over". No WPF types: the watchdog uses it too.
/// </summary>
internal static class NotificationBannerSettings
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private static readonly object Gate = new();

    private static string BackupPath => Path.Combine(Log.Folder, "notification-banners-original.txt");

    public static bool HasPendingRestore => File.Exists(BackupPath);

    /// <summary>Turns Windows' banner off for every app known to the notification settings (and remembers the old value).</summary>
    public static void TakeOverAll()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Key);
            foreach (string app in root?.GetSubKeyNames() ?? []) TakeOver(app);
        }
        catch (Exception ex)
        {
            Log.Error("Turning off Windows notification banners failed", ex);
        }
    }

    /// <summary>Turns Windows' banner off for one app (a new app's key appears with its first notification).</summary>
    public static void TakeOver(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return;
        lock (Gate)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{Key}\{aumid}");
                object? current = key.GetValue("ShowBanner");
                if (current is int value && value == 0 && Saved().ContainsKey(aumid)) return; // already ours
                if (current is int and 0) return; // the user turned this app's banners off: leave it, nothing to restore
                File.AppendAllLines(BackupPath, [$"{aumid}\t{(current is int v ? v.ToString() : "-")}"]);
                key.SetValue("ShowBanner", 0, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                Log.Error($"Turning off the Windows banner for {aumid} failed", ex);
            }
        }
    }

    /// <summary>Writes every saved value back and deletes the backup. Safe to call any number of times, from any process.</summary>
    public static void RestoreNow()
    {
        lock (Gate)
        {
            if (!HasPendingRestore) return;
            try
            {
                foreach (var (aumid, original) in Saved())
                {
                    using var key = Registry.CurrentUser.CreateSubKey($@"{Key}\{aumid}");
                    if (original == "-") key.DeleteValue("ShowBanner", throwOnMissingValue: false);
                    else key.SetValue("ShowBanner", int.Parse(original), RegistryValueKind.DWord);
                }
                File.Delete(BackupPath);
                Log.Info("Windows notification banners restored");
            }
            catch (Exception ex)
            {
                Log.Error("Restoring Windows notification banners failed", ex);
            }
        }
    }

    private static Dictionary<string, string> Saved()
    {
        var saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(BackupPath)) return saved;
        foreach (var line in File.ReadAllLines(BackupPath))
        {
            var parts = line.Split('\t');
            if (parts.Length == 2) saved.TryAdd(parts[0], parts[1]); // the first value saved is the original
        }
        return saved;
    }
}
