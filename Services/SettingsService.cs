using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkylineShell.Services;

/// <summary>A pinned dock item.</summary>
public sealed class DockPin
{
    public string Name { get; set; } = "";

    /// <summary>What is launched: a .lnk, an executable, or shell:AppsFolder\AUMID for Store apps.</summary>
    public string Path { get; set; } = "";

    public string? Arguments { get; set; }

    /// <summary>AppUserModelID (from the shortcut or the Store app) used to match running windows.</summary>
    public string? Aumid { get; set; }

    /// <summary>Executable the shortcut points to, used to match running windows without an AUMID.</summary>
    public string? ExePath { get; set; }

    /// <summary>
    /// Where the pin came from: "Windows" (imported or synced from the Windows taskbar pins) or "SkylineShell" (drag and drop,
    /// Add App…, Keep in Dock). Two-way sync removes only "Windows" pins. Null on pins from before v8 (assigned at the
    /// first sync from whether the app is pinned on the taskbar).
    /// </summary>
    public string? Origin { get; set; }
}

public sealed class LauncherItem
{
    public string Name { get; set; } = "";

    /// <summary>Executable (name on PATH / App Paths, or full path), folder or URL.</summary>
    public string Command { get; set; } = "";

    public string? Arguments { get; set; }

    /// <summary>Optional icon (.ico/.png/.exe) shown before the name in the bar.</summary>
    public string? Icon { get; set; }

    /// <summary>Bring the app's most recent window forward instead of starting another instance.</summary>
    public bool FocusExisting { get; set; } = true;

    /// <summary>A click always opens a new window (overrides FocusExisting); Shift/middle click then does the same.</summary>
    public bool AlwaysNew { get; set; }

    /// <summary>The bar item's tooltip, describing what a click does for this item.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ClickHint => AlwaysNew ? "Click: open a new window" : "Click: switch to it (or open it) · Shift+click or middle-click: new window";
}

/// <summary>A tray icon Skyline Shell has seen, keyed by executable path + icon GUID/uID (stable across restarts).</summary>
public sealed class TrayItemSetting
{
    public string Key { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Show (in the bar), Overflow (behind the chevron) or Hidden.</summary>
    public string Mode { get; set; } = "Overflow";

    public int Order { get; set; }

    /// <summary>Last tooltip the app gave its icon (shown on the Tray page while the app is not running).</summary>
    public string? LastTooltip { get; set; }

    /// <summary>Cached copy of the last icon (PNG under %LOCALAPPDATA%\SkylineShell\TrayIcons).</summary>
    public string? IconFile { get; set; }
}

public sealed class AppSettings
{
    public const int CurrentVersion = 14;

    /// <summary>Schema version; 0 when read from a v1 file.</summary>
    public int Version { get; set; }

    /// <summary>
    /// Bar and dock theme: "System" (follow Windows, live), "Light", "Dark", "Terminal" (Windows Terminal's background) or
    /// "Custom" (<see cref="BackgroundColor"/>; text colours follow its brightness). Independent from the Windows theme
    /// except for "System".
    /// </summary>
    public string Theme { get; set; } = "System";

    /// <summary>Bar and panel tint as #RRGGBB; null uses the theme default (graphite #2E2E30 / light #F2F2F5).</summary>
    public string? BackgroundColor { get; set; }

    /// <summary>Tint opacity over the blur, 0–1 (30 % by default).</summary>
    public double BackgroundOpacity { get; set; } = 0.3;

    /// <summary>Acrylic blur behind the bar and panels (needs Windows "Transparency effects").</summary>
    public bool Blur { get; set; } = true;

    public bool ShowOnAllMonitors { get; set; }
    public bool Use24HourClock { get; set; } = true;

    // Left / centre
    public bool ShowActiveApp { get; set; } = true;
    public bool ShowAppMenus { get; set; } = true;
    public bool ShowQuickLaunch { get; set; } = true;

    // Right
    /// <summary>Host the notification area (tray icons) in the bar instead of the Windows taskbar.</summary>
    public bool HostTray { get; set; } = true;

    /// <summary>
    /// Show the Skyline Shell dock and hide the native Windows taskbar (restored when off or on quit). On for a first run;
    /// existing settings files keep their own value.
    /// </summary>
    public bool DockEnabled { get; set; } = true;

    /// <summary>AlwaysVisible (reserves space like the taskbar), AutoHide (slides in at the bottom edge) or Overlay.</summary>
    public string DockMode { get; set; } = "AlwaysVisible";

    /// <summary>Icon size in DIPs (24–64). Padding, corners, dots, badges and labels scale with it.</summary>
    public double DockIconSize { get; set; } = 40;

    public double DockSpacing { get; set; } = 6;

    /// <summary>Corner radius at 48 px icons; it scales with the icon size.</summary>
    public double DockCornerRadius { get; set; } = 18;

    /// <summary>Icon scale under the pointer: 1.0 = magnification off, up to 1.8.</summary>
    public double DockMagnificationScale { get; set; } = 1.4;

    /// <summary>Put a separator between pinned apps and other running apps.</summary>
    public bool DockSeparateRunning { get; set; }

    /// <summary>Clicking the app that is already in front: "Minimize" (like the Windows taskbar) or "Nothing".</summary>
    public string DockClickActive { get; set; } = "Minimize";

    /// <summary>Show the Downloads stack next to the Recycle Bin.</summary>
    public bool DockShowDownloads { get; set; }

    /// <summary>Dock-only appearance overrides; null means "same as the menu bar".</summary>
    public string? DockBackgroundColor { get; set; }
    public double? DockOpacity { get; set; }
    public bool? DockBlur { get; set; }

    public List<DockPin> DockPins { get; set; } = [];

    /// <summary>Sync with Windows taskbar pins: "Off", "Add" (new pins are added) or "TwoWay" (default: unpinning in Windows also
    /// removes pins that came from Windows).</summary>
    public string DockTaskbarSync { get; set; } = "TwoWay";

    /// <summary>The Windows taskbar pins at the last sync (null until the first one): only pins not in it count as new.</summary>
    public List<DockPin>? DockTaskbarSeen { get; set; }

    /// <summary>Apps removed from the dock by hand: taskbar sync never adds them back (pinning them in Skyline Shell clears it).</summary>
    public List<DockPin> DockRemovedPins { get; set; } = [];

    /// <summary>Set once the Windows taskbar pins were imported (first dock run).</summary>
    public bool DockPinsImported { get; set; }

    /// <summary>Move app windows whose top edge ends up under the bar (apps restoring y = 0, ignoring the work area).</summary>
    public bool KeepWindowsBelowBar { get; set; } = true;

    /// <summary>Executable names (e.g. "obs64") the window guard never moves.</summary>
    public List<string> KeepBelowBarExclusions { get; set; } = [];

    /// <summary>Every tray icon seen so far, with its mode and position.</summary>
    public List<TrayItemSetting> TrayItems { get; set; } = [];

    /// <summary>Mode given to tray icons seen for the first time: Show or Overflow.</summary>
    public string TrayNewIconMode { get; set; } = "Overflow";

    /// <summary>Info, or Debug for verbose tray-protocol and keyboard-layout logging.</summary>
    public string LogLevel { get; set; } = "Info";

    public bool ShowNowPlaying { get; set; }
    public bool ShowKeyboardLayout { get; set; } = true;
    public bool ShowSpotlight { get; set; } = true;
    public bool ShowControlCenter { get; set; } = true;
    public bool ShowWifi { get; set; } = true;
    public bool ShowBluetooth { get; set; }
    public bool ShowSound { get; set; }
    public bool ShowBrightness { get; set; }
    public bool ShowBattery { get; set; } = true;
    public bool ShowBatteryPercentage { get; set; } = true;

    /// <summary>Menu bar icon size in px (12-22; 16 = the standard size). Text (clock, battery %, language) keeps its size.</summary>
    public double MenuBarIconSize { get; set; } = 16;
    public bool ShowClock { get; set; } = true;

    /// <summary>
    /// Master switch (Preferences > General > Enable Skyline Shell). Off: every module is off at once (classic Windows look)
    /// while the module switches below keep their values; starting Skyline Shell again turns it back on.
    /// </summary>
    public bool ShellEnabled { get; set; } = true;

    /// <summary>The master switch as MacBar (the app's former name) saved it; moved to <see cref="ShellEnabled"/> on load.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("MacBarEnabled")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyMacBarEnabled { get; set; }

    /// <summary>The menu bar (and with it tray hosting, the window guard and the Win+A / Win+N panels).</summary>
    public bool ShowMenuBar { get; set; } = true;

    /// <summary>
    /// Show every app's notifications as macOS-style banners and in the list under the clock (Windows' own banners are
    /// switched off meanwhile and come back when this is off or Skyline Shell quits).
    /// </summary>
    public bool ShowNotifications { get; set; } = true;

    /// <summary>
    /// What happens when an update is available: "Automatic" (download, verify and install), "Ask" (the default: ask
    /// first) or "Off" (no checks at all, only "Check for updates" in Preferences).
    /// </summary>
    public string UpdateMode { get; set; } = "Ask";

    /// <summary>When the last update check succeeded (UTC), shown in Preferences.</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>Win+A toggles Skyline Shell's Control Center instead of Windows Quick Settings.</summary>
    public bool WinAControlCenter { get; set; } = true;

    /// <summary>Win+N toggles Skyline Shell's calendar instead of the Windows notification centre (off by default).</summary>
    public bool WinNCalendar { get; set; }

    /// <summary>Control Center tiles in order (ids, see ControlCenterTiles.All). Tiles not in the list are hidden.</summary>
    public List<string>? ControlCenterTiles { get; set; }

    /// <summary>Use the bundled macOS cursors while Skyline Shell runs (the user's scheme is restored on quit or when turned off).</summary>
    public bool UseMacCursors { get; set; } = true;

    /// <summary>
    /// Start Skyline Shell as administrator at login (a scheduled task with highest privileges), so it can control elevated
    /// apps. Off by default; see README for the trade-offs.
    /// </summary>
    public bool RunAsAdmin { get; set; }

    public List<LauncherItem> Launchers { get; set; } =
    [
        new() { Name = "Terminal", Command = "wt.exe" },
        new() { Name = "Files", Command = "explorer.exe" },
    ];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Loads and saves %APPDATA%\SkylineShell\settings.json.</summary>
internal sealed class SettingsService
{
    private readonly string _path = Path.Combine(Log.Folder, "settings.json");

    public AppSettings Current { get; private set; } = new();

    /// <summary>Schema version the file had before this run's migration (null when no migration happened).</summary>
    public int? MigratedFrom { get; private set; }

    public event Action? Changed;

    public void Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                Current = JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
                if (Current.Version < AppSettings.CurrentVersion) Migrate(Current);
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Settings file is unreadable, using defaults", ex);
            try { File.Copy(_path, _path + ".bad", overwrite: true); } catch { }
        }
        Current = new AppSettings { Version = AppSettings.CurrentVersion };
        Save();
    }

    /// <summary>v1 → v2: Bluetooth, Sound and Brightness moved into Control Center. v2 → v3: tray items keyed by exe path (old per-exe-name lists are dropped).</summary>
    private void Migrate(AppSettings settings)
    {
        MigratedFrom = settings.Version;
        if (settings.Version < 2)
        {
            settings.ShowBluetooth = false;
            settings.ShowSound = false;
            settings.ShowBrightness = false;
        }
        if (settings.Version < 5 && settings.DockIconSize >= 48)
            settings.DockIconSize = 40; // the v4 dock was too big; v5 defaults to 40 px icons with 1.4x magnification
        if (settings.Version < 6 && settings.BackgroundColor != null && settings.Theme is not ("Custom" or "Terminal"))
            settings.Theme = "Custom"; // v6: a background colour is used only by the Custom theme
        if (settings.Version < 8 && settings.DockTaskbarSync == "Add")
            settings.DockTaskbarSync = "TwoWay"; // v8: Two-way is the default (v7's default was Add)
        if (settings.Version < 13)
        {
            // v13: the app was renamed from MacBar. The master switch and the pin origin had the old name in them.
            if (settings.LegacyMacBarEnabled is bool enabled) settings.ShellEnabled = enabled;
            foreach (var pin in settings.DockPins.Where(p => p.Origin == "MacBar")) pin.Origin = "SkylineShell";
        }
        settings.LegacyMacBarEnabled = null;
        settings.Version = AppSettings.CurrentVersion;
        Save();
        Log.Info($"Migrated settings to v{AppSettings.CurrentVersion}");
    }

    /// <summary>The self-test changes settings in memory only; nothing is written while this is set.</summary>
    public bool ReadOnly { get; set; }

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Log.Folder);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, SettingsJsonContext.Default.AppSettings));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving settings failed", ex);
        }
    }

    /// <summary>Applies a change, persists it and notifies listeners.</summary>
    public void Update(Action<AppSettings> change)
    {
        change(Current);
        Save();
        Changed?.Invoke();
    }
}
