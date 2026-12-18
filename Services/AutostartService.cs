using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>Launch-at-login via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
internal static class AutostartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SkylineShell";

    private static string ExecutablePath => Environment.ProcessPath ?? throw new InvalidOperationException("Unknown process path");

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value &&
                   value.Trim('"').Equals(ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, $"\"{ExecutablePath}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Changing autostart failed", ex);
        }
    }
}
