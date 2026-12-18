namespace SkylineShell.Services;

/// <summary>
/// What is actually on: the master switch (<see cref="AppSettings.ShellEnabled"/>) and each module's own switch.
/// Tray hosting, the window guard and the Win+A / Win+N panels need the menu bar, so they are off without it. Every
/// change applies live (App.ApplyModules).
/// </summary>
internal static class Modules
{
    private static AppSettings S => App.Settings.Current;

    public static bool Enabled => S.ShellEnabled;
    public static bool MenuBar => Enabled && S.ShowMenuBar;
    public static bool TrayHosting => MenuBar && S.HostTray;
    public static bool Dock => Enabled && S.DockEnabled;
    public static bool WindowGuard => MenuBar && S.KeepWindowsBelowBar;
    public static bool Cursors => Enabled && S.UseMacCursors;
    public static bool Notifications => Enabled && S.ShowNotifications;
    public static bool WinA => MenuBar && S.ShowControlCenter && S.WinAControlCenter;
    public static bool WinN => MenuBar && S.ShowClock && S.WinNCalendar;

    /// <summary>The low-level keyboard hook: for the layout indicator in the bar and the Win-key panels.</summary>
    public static bool KeyboardHook => (MenuBar && S.ShowKeyboardLayout) || WinA || WinN;
}
