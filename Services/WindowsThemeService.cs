using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// The Windows app and system theme (Settings > Personalization > Colors > "Choose your mode"), used by Control Center's
/// Dark mode tile. Independent from Skyline Shell's own bar/dock theme unless that is set to "Follow Windows".
/// </summary>
internal static class WindowsThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// <summary>True when Windows apps use the dark theme.</summary>
    public static bool IsDark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
    }

    /// <summary>Switches both the app and the system (taskbar, Start) theme, then tells every window.</summary>
    public static void SetDark(bool dark)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
            {
                key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            // Like Settings does: apps (and Skyline Shell itself, when it follows Windows) react to "ImmersiveColorSet".
            SendMessageTimeout((IntPtr)0xFFFF, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "ImmersiveColorSet", 0x0002 /* SMTO_ABORTIFHUNG */, 200, out _);
            Log.Info($"Windows theme set to {(dark ? "dark" : "light")}");
        }
        catch (Exception ex)
        {
            Log.Error("Switching the Windows theme failed", ex);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
