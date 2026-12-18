using System.IO;
using System.Text.Json.Nodes;

namespace SkylineShell.Services;

/// <summary>
/// Guards an update: before the installer runs, a marker records the target version, the installers and whether
/// autostart was on. Each start of that version counts as an attempt; 30 s of running marks it healthy (the marker goes,
/// autostart is put back if the installer dropped it, and the installer is kept as the rollback for the next update).
/// If the new version failed to start twice (crashed before becoming healthy; the watchdog restored the taskbar each
/// time), the third start restores the classic Windows look instead of starting and points to the previous installer.
/// </summary>
internal static class UpdateHealth
{
    private static string MarkerPath => Path.Combine(Log.Folder, "update-pending.json");

    public static string UpdatesFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkylineShell", "Updates");

    /// <summary>The installer of the version before the last update, if one was downloaded.</summary>
    public static string? PreviousInstaller =>
        Directory.Exists(UpdatesFolder)
            ? Directory.GetFiles(UpdatesFolder, "previous-*.exe").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;

    /// <summary>Called right before the installer is started.</summary>
    public static void BeginUpdate(UpdateVersion target, string installer)
    {
        var marker = new JsonObject
        {
            ["version"] = target.ToString(),
            ["from"] = UpdateVersion.Current.ToString(),
            ["installer"] = installer,
            ["previous"] = PreviousInstaller,
            ["autostart"] = AutostartService.IsEnabled,
            ["starts"] = 0,
        };
        Directory.CreateDirectory(Log.Folder);
        File.WriteAllText(MarkerPath, marker.ToJsonString());
    }

    /// <summary>
    /// Counts a start of the updated version. False means it already failed to start twice: the classic look was
    /// restored and the app must not start its shell.
    /// </summary>
    public static bool OnStartup()
    {
        // With administrator rights the marker in the user-writable data folder is left alone (a planted link could
        // redirect an elevated write or delete). Updates never install while elevated, so there is nothing to guard.
        if (WindowActions.IsSelfElevated) return true;
        var marker = Read();
        if (marker is null) return true;
        if (!UpdateVersion.TryParse((string?)marker["version"], out var target) || UpdateVersion.Current != target)
        {
            // The installer did not run to the end (still the old version) or a newer one came since: nothing to guard.
            Log.Info($"Update marker for {marker["version"]} cleared (running {UpdateVersion.Current})");
            Delete();
            return true;
        }
        int starts = ((int?)marker["starts"] ?? 0) + 1;
        marker["starts"] = starts;
        File.WriteAllText(MarkerPath, marker.ToJsonString());
        if (starts <= 2) return true;

        Delete(); // the next manual start tries again
        TaskbarService.RestoreNow();
        CursorService.RestoreNow();
        NotificationBannerSettings.RestoreNow();
        string? previous = (string?)marker["previous"] is { } p && File.Exists(p) ? p : null;
        Log.Error($"Skyline Shell {target} failed to start twice after an update; classic Windows look restored. " +
                  $"Previous installer: {previous ?? "none kept"}", null);
        System.Windows.MessageBox.Show(
            $"Skyline Shell {target} did not start correctly twice after the update, so the classic Windows look is back.\n\n" +
            (previous != null
                ? $"To go back to the previous version, run:\n{previous}"
                : $"To go back to the previous version, download it from:\n{UpdateService.ReleasesUrl}"),
            "Skyline Shell", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        return false;
    }

    /// <summary>The updated version has run for a while: the update worked.</summary>
    public static void MarkHealthy()
    {
        if (WindowActions.IsSelfElevated) return; // see OnStartup: no file operations with administrator rights
        var marker = Read();
        if (marker is null) return;
        try
        {
            if ((bool?)marker["autostart"] == true && !AutostartService.IsEnabled) AutostartService.SetEnabled(true);
            // Keep this version's installer as the rollback for the next update; older ones go. Not with administrator
            // rights: no deletes or renames in the user-writable updates folder then.
            if (!WindowActions.IsSelfElevated && (string?)marker["installer"] is { } installer && File.Exists(installer))
            {
                foreach (var old in Directory.GetFiles(UpdatesFolder, "previous-*.exe")) File.Delete(old);
                File.Move(installer, Path.Combine(UpdatesFolder, "previous-" + Path.GetFileName(installer)));
            }
            Log.Info($"Update to {marker["version"]} confirmed after {marker["starts"]} start(s)");
        }
        catch (Exception ex)
        {
            Log.Error("Finishing the update failed", ex);
        }
        Delete();
    }

    /// <summary>Drops a pending-update marker without acting on it (the self-test's simulated update).</summary>
    internal static void ClearPending() => Delete();

    private static JsonObject? Read()
    {
        try
        {
            return File.Exists(MarkerPath) ? JsonNode.Parse(File.ReadAllText(MarkerPath)) as JsonObject : null;
        }
        catch (Exception ex)
        {
            Log.Error("Unreadable update marker; ignoring it", ex);
            Delete();
            return null;
        }
    }

    private static void Delete()
    {
        if (WindowActions.IsSelfElevated) return;
        try
        {
            File.Delete(MarkerPath);
        }
        catch
        {
            // already gone
        }
    }
}
