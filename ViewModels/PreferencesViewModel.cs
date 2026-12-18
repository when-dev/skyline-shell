using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SkylineShell.Interop;
using SkylineShell.Services;

namespace SkylineShell.ViewModels;

/// <summary>One quick-launch item in Preferences. Every edit is saved immediately.</summary>
public sealed class LauncherRow : ObservableObject
{
    private readonly Action _changed;
    private string _name, _command;
    private string? _arguments, _icon;
    private bool _focusExisting, _alwaysNew;

    public LauncherRow(LauncherItem item, Action changed)
    {
        _name = item.Name;
        _command = item.Command;
        _arguments = item.Arguments;
        _icon = item.Icon;
        _focusExisting = item.FocusExisting;
        _alwaysNew = item.AlwaysNew;
        _changed = changed;
    }

    public string Name { get => _name; set { if (Set(ref _name, value)) _changed(); } }
    public string Command { get => _command; set { if (Set(ref _command, value)) _changed(); } }
    public string? Arguments { get => _arguments; set { if (Set(ref _arguments, value)) _changed(); } }

    public string? Icon
    {
        get => _icon;
        set
        {
            if (Set(ref _icon, string.IsNullOrWhiteSpace(value) ? null : value)) _changed();
        }
    }

    public bool FocusExisting
    {
        get => _focusExisting;
        set { if (Set(ref _focusExisting, value)) _changed(); }
    }

    public bool AlwaysNew
    {
        get => _alwaysNew;
        set { if (Set(ref _alwaysNew, value)) _changed(); }
    }

    internal LauncherItem ToItem() => new()
    {
        Name = Name.Trim(), Command = Command.Trim(), Arguments = string.IsNullOrWhiteSpace(Arguments) ? null : Arguments.Trim(),
        Icon = Icon, FocusExisting = FocusExisting, AlwaysNew = AlwaysNew,
    };
}

/// <summary>One remembered tray item on the Tray page (running or not).</summary>
/// <summary>A Control Center tile in Preferences: shown or not, reordered by its drag handle.</summary>
public sealed class CcTileRow(string id, string name, string glyph, bool shown, bool supported, Action changed) : ObservableObject
{
    private bool _shown = shown, _dropBefore;

    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Glyph { get; } = glyph;
    public bool Supported { get; } = supported;
    public string? Note => Supported ? null : "Not available on this PC (hidden automatically)";

    public bool Shown
    {
        get => _shown;
        set
        {
            if (Set(ref _shown, value)) changed();
        }
    }

    public bool DropBefore { get => _dropBefore; set => Set(ref _dropBefore, value); }
}

public sealed class TrayItemRow : ObservableObject
{
    private bool _dropBefore;

    internal TrayItemRow(TrayItemSetting setting, TrayIcon? live)
    {
        Setting = setting;
        Running = live != null;
        Icon = live?.Icon ?? CachedIcon(setting.IconFile) ?? (setting.ExePath.Length > 0 && File.Exists(setting.ExePath) ? ShellIcons.Get(setting.ExePath, 32) : null);
        ToolTip = live?.Tip is { Length: > 0 } tip ? tip : setting.LastTooltip;
    }

    /// <summary>The icon the app last showed (cached when it was running).</summary>
    private static ImageSource? CachedIcon(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public string? ToolTip { get; }

    internal TrayItemSetting Setting { get; }
    public ImageSource? Icon { get; }
    public string Name => Setting.Name;
    public string ExePath => Setting.ExePath;
    public bool Running { get; }
    public string Status => Running ? "" : "not running";
    public string GroupName => "tray-" + Setting.Key; // unique radio group per row

    public bool IsShow { get => Setting.Mode == TrayModes.Show; set { if (value) SetMode(TrayModes.Show); } }
    public bool IsOverflow { get => Setting.Mode == TrayModes.Overflow; set { if (value) SetMode(TrayModes.Overflow); } }
    public bool IsHidden { get => Setting.Mode == TrayModes.Hidden; set { if (value) SetMode(TrayModes.Hidden); } }

    public bool DropBefore
    {
        get => _dropBefore;
        set => Set(ref _dropBefore, value);
    }

    private void SetMode(string mode)
    {
        App.Settings.Update(_ => Setting.Mode = mode);
        OnPropertyChanged(nameof(IsShow));
        OnPropertyChanged(nameof(IsOverflow));
        OnPropertyChanged(nameof(IsHidden));
    }
}

public sealed class PreferencesViewModel : ObservableObject
{
    private string _page = "General";
    private string _traySearch = "";
    private string _colorStatus = "";

    public PreferencesViewModel()
    {
        foreach (var item in Settings.Launchers) Launchers.Add(new LauncherRow(item, SaveLaunchers));
        LoadCcRows();
        AddLauncherCommand = new RelayCommand(() =>
        {
            Launchers.Add(new LauncherRow(new LauncherItem { Name = "New", Command = "" }, SaveLaunchers));
            SaveLaunchers();
        });
        RemoveLauncherCommand = new RelayCommand(p =>
        {
            if (p is LauncherRow row && Launchers.Remove(row)) SaveLaunchers();
        });
        BrowseCommand = new RelayCommand(p =>
        {
            if (p is not LauncherRow row) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe;*.lnk;*.bat;*.cmd|All files|*.*" };
            if (dialog.ShowDialog() != true) return;
            row.Command = dialog.FileName;
            if (row.Name is "" or "New") row.Name = Path.GetFileNameWithoutExtension(dialog.FileName);
        });
        BrowseIconCommand = new RelayCommand(p =>
        {
            if (p is not LauncherRow row) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Icons|*.ico;*.png;*.exe;*.dll|All files|*.*" };
            if (dialog.ShowDialog() == true) row.Icon = dialog.FileName;
        });
        OpenFolderCommand = new RelayCommand(() => SystemActions.Open(Log.Folder));
        ShowPageCommand = new RelayCommand(p => Page = p as string ?? "General");

        SetColorCommand = new RelayCommand(p => ApplyColor(p as string));
        ResetColorCommand = new RelayCommand(() => ApplyColor(null));
        PickColorCommand = new RelayCommand(p => PickColor(p as System.Windows.Window));
        MatchTerminalCommand = new RelayCommand(() => SetTheme("Terminal"));

        ResetTrayCommand = new RelayCommand(() => ShowResetConfirm = true);
        CancelResetTrayCommand = new RelayCommand(() => ShowResetConfirm = false);
        ConfirmResetTrayCommand = new RelayCommand(() =>
        {
            ShowResetConfirm = false;
            TrayViewModel.ResetLayout();
            App.TrayHost.Recollect("reset");
            RefreshTray();
            OnPropertyChanged(nameof(NewIconsShow));
            OnPropertyChanged(nameof(NewIconsOverflow));
            OnPropertyChanged(nameof(NewIconsLikeWindows));
            ShowTrayStatusLater("Reset done: order, modes and New icons are back to the defaults.");
        });
        RefreshTrayCommand = new RelayCommand(() =>
        {
            App.TrayHost.Recollect("Refresh tray button");
            ShowTrayStatusLater("Asked running apps to register their tray icons again.");
        });
        RefreshTray();
        App.TrayHost.Changed += OnTrayChanged;
        UpdateService.Changed += OnUpdateChanged;
        CheckForUpdatesCommand = new RelayCommand(() => _ = UpdateService.CheckAsync(manual: true));
        InstallUpdateCommand = new RelayCommand(() =>
        {
            if (UpdateService.Available is { } manifest) _ = UpdateService.InstallAsync(manifest);
        });
        ReleaseNotesCommand = new RelayCommand(() =>
            SystemActions.Open((UpdateService.Available?.NotesUrl ?? new Uri(ReleaseNotesUrl)).ToString()));
    }

    private string _liveSignature = "";

    /// <summary>Icons that only change their image (e.g. a CPU meter every second) do not rebuild the list.</summary>
    private void OnTrayChanged()
    {
        string signature = string.Join("|", App.TrayHost.Icons.Select(i => i.SettingsKey).Order());
        if (signature == _liveSignature) return;
        _liveSignature = signature;
        RefreshTray();
    }

    private static AppSettings Settings => App.Settings.Current;

    private void Update(Action<AppSettings> change, string property)
    {
        App.Settings.Update(change);
        OnPropertyChanged(property);
    }

    // ---------------- Pages ----------------

    /// <summary>General, MenuBar, Tray or QuickLaunch.</summary>
    public string Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            OnPropertyChanged(nameof(IsGeneral));
            OnPropertyChanged(nameof(IsMenuBar));
            OnPropertyChanged(nameof(IsTray));
            OnPropertyChanged(nameof(IsQuickLaunch));
            OnPropertyChanged(nameof(IsAppearance));
            OnPropertyChanged(nameof(IsDock));
            OnPropertyChanged(nameof(IsControlCenter));
        }
    }

    public bool IsGeneral { get => _page == "General"; set { if (value) Page = "General"; } }
    public bool IsMenuBar { get => _page == "MenuBar"; set { if (value) Page = "MenuBar"; } }
    public bool IsTray { get => _page == "Tray"; set { if (value) Page = "Tray"; } }
    public bool IsQuickLaunch { get => _page == "QuickLaunch"; set { if (value) Page = "QuickLaunch"; } }
    public bool IsAppearance { get => _page == "Appearance"; set { if (value) Page = "Appearance"; } }
    public bool IsDock { get => _page == "Dock"; set { if (value) Page = "Dock"; } }
    public bool IsControlCenter { get => _page == "ControlCenter"; set { if (value) Page = "ControlCenter"; } }

    // ---------------- Master switch and modules ----------------

    /// <summary>Enable Skyline Shell: off turns every module off at once (classic Windows look); the module switches keep their values.</summary>
    public bool ShellEnabled { get => Settings.ShellEnabled; set => Update(s => s.ShellEnabled = value, nameof(ShellEnabled)); }

    public bool ShowMenuBar { get => Settings.ShowMenuBar; set => Update(s => s.ShowMenuBar = value, nameof(ShowMenuBar)); }
    public bool WinAControlCenter { get => Settings.WinAControlCenter; set => Update(s => s.WinAControlCenter = value, nameof(WinAControlCenter)); }
    public bool WinNCalendar { get => Settings.WinNCalendar; set => Update(s => s.WinNCalendar = value, nameof(WinNCalendar)); }

    public ICommand RestoreClassicCommand { get; } = new RelayCommand(App.RestoreClassicAndQuit);

    // ---------------- Notifications ----------------

    public bool ShowNotifications
    {
        get => Settings.ShowNotifications;
        set
        {
            Update(s => s.ShowNotifications = value, nameof(ShowNotifications));
            OnPropertyChanged(nameof(NotificationStatus));
        }
    }

    /// <summary>A policy (often set by "debloat" tools) stops every app's notifications, Skyline Shell's included.</summary>
    public bool NotificationsBlocked => NotificationAccess.IsBlocked;

    public string NotificationStatus =>
        NotificationsBlocked ? "Windows notifications are switched off by a policy, so no app can notify you. Turn them on to see messages from Telegram and other apps."
        : !Settings.ShowNotifications ? "Off: Windows shows its own notifications."
        : App.Notifications?.Access == Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Denied
            ? "Windows does not let Skyline Shell read notifications: allow it in Settings > Privacy & security > Notifications."
            : "Banners at the top right; the list is under the clock. Windows' own banners are hidden meanwhile.";

    public ICommand TurnOnNotificationsCommand => new RelayCommand(() =>
    {
        bool ok = NotificationAccess.TurnOn();
        if (ok && App.Notifications is { } service && Settings.ShowNotifications)
        {
            service.Stop();
            service.Start();
        }
        OnPropertyChanged(nameof(NotificationsBlocked));
        OnPropertyChanged(nameof(NotificationStatus));
    });

    // ---------------- Control Center tiles ----------------

    public ObservableCollection<CcTileRow> CcRows { get; } = [];

    private void LoadCcRows()
    {
        CcRows.Clear();
        var shown = ControlCenterTileCatalog.Shown;
        var order = shown.Concat(ControlCenterTileCatalog.Defaults.Where(id => !shown.Contains(id)));
        foreach (string id in order)
        {
            var info = ControlCenterTileCatalog.All.First(t => t.Id == id);
            bool supported;
            try
            {
                supported = info.Supported();
            }
            catch
            {
                supported = false;
            }
            CcRows.Add(new CcTileRow(info.Id, info.Name, info.Glyph, shown.Contains(id), supported, SaveCcRows));
        }
    }

    private void SaveCcRows() => App.Settings.Update(s => s.ControlCenterTiles = CcRows.Where(r => r.Shown).Select(r => r.Id).ToList());

    internal void MoveCcRow(CcTileRow row, CcTileRow? before)
    {
        CcRows.Remove(row);
        int index = before is null ? CcRows.Count : CcRows.IndexOf(before);
        CcRows.Insert(index < 0 ? CcRows.Count : index, row);
        SaveCcRows();
    }

    public ICommand ResetCcCommand => new RelayCommand(() =>
    {
        App.Settings.Update(s => s.ControlCenterTiles = null);
        LoadCcRows();
    });

    // ---------------- Dock ----------------

    public bool DockEnabled { get => Settings.DockEnabled; set => Update(s => s.DockEnabled = value, nameof(DockEnabled)); }

    public bool DockAlwaysVisible { get => Settings.DockMode is not ("AutoHide" or "Overlay"); set { if (value) SetDockMode("AlwaysVisible"); } }
    public bool DockAutoHide { get => Settings.DockMode == "AutoHide"; set { if (value) SetDockMode("AutoHide"); } }
    public bool DockOverlay { get => Settings.DockMode == "Overlay"; set { if (value) SetDockMode("Overlay"); } }

    private void SetDockMode(string mode)
    {
        App.Settings.Update(s => s.DockMode = mode);
        OnPropertyChanged(nameof(DockAlwaysVisible));
        OnPropertyChanged(nameof(DockAutoHide));
        OnPropertyChanged(nameof(DockOverlay));
    }

    public double DockIconSize { get => Settings.DockIconSize; set => Update(s => s.DockIconSize = Math.Round(Math.Clamp(value, 24, 64)), nameof(DockIconSize)); }
    public double DockSpacing { get => Settings.DockSpacing; set => Update(s => s.DockSpacing = Math.Round(Math.Clamp(value, 0, 20)), nameof(DockSpacing)); }
    public double DockCornerRadius { get => Settings.DockCornerRadius; set => Update(s => s.DockCornerRadius = Math.Round(Math.Clamp(value, 0, 32)), nameof(DockCornerRadius)); }

    /// <summary>1.0 (off) to 1.8.</summary>
    public double DockMagnificationScale
    {
        get => Settings.DockMagnificationScale;
        set
        {
            Update(s => s.DockMagnificationScale = Math.Round(Math.Clamp(value, 1, 1.8), 2), nameof(DockMagnificationScale));
            OnPropertyChanged(nameof(DockMagnificationText));
        }
    }

    /// <summary>Magnification as a whole-number slider (100 = off … 180).</summary>
    public double DockMagnificationPercent
    {
        get => Math.Round(Settings.DockMagnificationScale * 100);
        set
        {
            Update(s => s.DockMagnificationScale = Math.Clamp(Math.Round(value) / 100, 1, 1.8), nameof(DockMagnificationPercent));
            OnPropertyChanged(nameof(DockMagnificationText));
        }
    }

    public string DockMagnificationText => Settings.DockMagnificationScale <= 1.001 ? "Off" : $"{Settings.DockMagnificationScale:0.0}×";

    public bool DockSeparateRunning { get => Settings.DockSeparateRunning; set => Update(s => s.DockSeparateRunning = value, nameof(DockSeparateRunning)); }
    public bool DockShowDownloads { get => Settings.DockShowDownloads; set => Update(s => s.DockShowDownloads = value, nameof(DockShowDownloads)); }

    /// <summary>Dock-only colour, opacity and blur instead of the menu bar's.</summary>
    public bool DockOverrides
    {
        get => Settings.DockBackgroundColor != null || Settings.DockOpacity != null || Settings.DockBlur != null;
        set
        {
            App.Settings.Update(s =>
            {
                s.DockBackgroundColor = value ? s.BackgroundColor ?? ThemeService.ToHex(App.Theme.BaseColor) : null;
                s.DockOpacity = value ? s.BackgroundOpacity : null;
                s.DockBlur = value ? s.Blur : null;
            });
            OnPropertyChanged(nameof(DockOverrides));
            OnPropertyChanged(nameof(DockColorText));
            OnPropertyChanged(nameof(DockOpacityPercent));
            OnPropertyChanged(nameof(DockBlur));
        }
    }

    public string DockColorText
    {
        get => Settings.DockBackgroundColor ?? ColorText;
        set
        {
            if (ThemeService.TryParseColor(value) is Color c) Update(s => s.DockBackgroundColor = ThemeService.ToHex(c), nameof(DockColorText));
            else OnPropertyChanged();
        }
    }

    public double DockOpacityPercent
    {
        get => Math.Round((Settings.DockOpacity ?? Settings.BackgroundOpacity) * 100);
        set => Update(s => s.DockOpacity = Math.Clamp(value, 0, 100) / 100.0, nameof(DockOpacityPercent));
    }

    public bool DockBlur { get => Settings.DockBlur ?? Settings.Blur; set => Update(s => s.DockBlur = value, nameof(DockBlur)); }

    public string DockPinsSummary => Settings.DockPins.Count == 0 ? "No pinned apps" : string.Join(", ", Settings.DockPins.Select(p => p.Name));

    /// <summary>"Import now": adds the taskbar pins that are missing from the dock and says how many.</summary>
    public ICommand ReimportPinsCommand => new RelayCommand(() =>
    {
        int added = TaskbarPinSync.ImportNow();
        ImportStatus = added switch { 0 => "Nothing to add: every taskbar pin is already in the dock.", 1 => "Added 1 app.", _ => $"Added {added} apps." };
        OnPropertyChanged(nameof(DockPinsSummary));
    });

    private string _importStatus = "";
    public string ImportStatus { get => _importStatus; private set => Set(ref _importStatus, value); }

    public bool SyncOff { get => Settings.DockTaskbarSync == "Off"; set { if (value) SetSync("Off"); } }
    public bool SyncAdd { get => Settings.DockTaskbarSync == "Add"; set { if (value) SetSync("Add"); } }
    public bool SyncTwoWay { get => Settings.DockTaskbarSync is not ("Off" or "Add"); set { if (value) SetSync("TwoWay"); } }

    private void SetSync(string mode)
    {
        App.Settings.Update(s => s.DockTaskbarSync = mode);
        OnPropertyChanged(nameof(SyncOff));
        OnPropertyChanged(nameof(SyncAdd));
        OnPropertyChanged(nameof(SyncTwoWay));
    }

    public ICommand ShowPageCommand { get; }

    // ---------------- General ----------------

    public bool ThemeSystem { get => Settings.Theme is not ("Dark" or "Light" or "Terminal" or "Custom"); set { if (value) SetTheme("System"); } }
    public bool ThemeDark { get => Settings.Theme == "Dark"; set { if (value) SetTheme("Dark"); } }
    public bool ThemeLight { get => Settings.Theme == "Light"; set { if (value) SetTheme("Light"); } }
    public bool ThemeTerminal { get => Settings.Theme == "Terminal"; set { if (value) SetTheme("Terminal"); } }
    public bool ThemeCustom
    {
        get => Settings.Theme == "Custom";
        set
        {
            if (!value) return;
            // Start from the colour currently shown, so switching to Custom changes nothing until a colour is picked.
            App.Settings.Update(s => s.BackgroundColor ??= ThemeService.ToHex(App.Theme.BaseColor));
            SetTheme("Custom");
        }
    }

    private void SetTheme(string theme)
    {
        App.Settings.Update(s => s.Theme = theme);
        if (theme == "Terminal")
        {
            var (color, message) = TerminalTheme.ReadDefaultBackground();
            ColorStatus = color != null ? $"Following Windows Terminal: {message}" : message;
        }
        else ColorStatus = "";
        OnThemePropertiesChanged();
    }

    private void OnThemePropertiesChanged()
    {
        foreach (var name in new[] { nameof(ThemeSystem), nameof(ThemeDark), nameof(ThemeLight), nameof(ThemeTerminal), nameof(ThemeCustom), nameof(ColorText), nameof(IsCustomColor) })
            OnPropertyChanged(name);
    }

    public bool Autostart
    {
        get => AutostartService.IsEnabled || Settings.RunAsAdmin;
        set
        {
            AutostartService.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public bool ShowOnAllMonitors { get => Settings.ShowOnAllMonitors; set => Update(s => s.ShowOnAllMonitors = value, nameof(ShowOnAllMonitors)); }
    public bool Use24HourClock { get => Settings.Use24HourClock; set => Update(s => s.Use24HourClock = value, nameof(Use24HourClock)); }

    public bool KeepWindowsBelowBar { get => Settings.KeepWindowsBelowBar; set => Update(s => s.KeepWindowsBelowBar = value, nameof(KeepWindowsBelowBar)); }

    /// <summary>Comma-separated executable names the window guard leaves alone.</summary>
    public string KeepBelowBarExclusions
    {
        get => string.Join(", ", Settings.KeepBelowBarExclusions);
        set => Update(s => s.KeepBelowBarExclusions = value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList(), nameof(KeepBelowBarExclusions));
    }

    public bool DockClickMinimize { get => Settings.DockClickActive != "Nothing"; set { if (value) SetClickActive("Minimize"); } }
    public bool DockClickNothing { get => Settings.DockClickActive == "Nothing"; set { if (value) SetClickActive("Nothing"); } }

    private void SetClickActive(string value)
    {
        App.Settings.Update(s => s.DockClickActive = value);
        OnPropertyChanged(nameof(DockClickMinimize));
        OnPropertyChanged(nameof(DockClickNothing));
    }

    public bool UseMacCursors { get => Settings.UseMacCursors && CursorService.Available; set => Update(s => s.UseMacCursors = value, nameof(UseMacCursors)); }

    public bool MacCursorsAvailable => CursorService.Available;

    public string MacCursorsNote => CursorService.Available
        ? "Applied while Skyline Shell runs; your own cursors come back when you turn this off or quit Skyline Shell."
        : "The cursor files are not part of this build (their licence does not allow sharing them).";

    private bool _adminBusy;

    /// <summary>"Run Skyline Shell as administrator": creates or deletes the scheduled task (one UAC prompt).</summary>
    public bool RunAsAdmin
    {
        get => Settings.RunAsAdmin;
        set
        {
            if (value == Settings.RunAsAdmin || _adminBusy) return;
            _adminBusy = true;
            bool autostart = AutostartService.IsEnabled;
            Task.Run(() => value ? AdminService.Register() : AdminService.Unregister(autostart)).ContinueWith(t =>
            {
                _adminBusy = false;
                if (t.Result) App.Settings.Update(s => s.RunAsAdmin = value);
                AdminStatus = t.Result
                    ? value ? "Skyline Shell will start as administrator at login. Restart it now to use it at once." : "Skyline Shell starts normally again."
                    : "Windows did not allow the change (the UAC prompt was declined or failed).";
                OnPropertyChanged(nameof(RunAsAdmin));
                OnPropertyChanged(nameof(Autostart));
                OnPropertyChanged(nameof(CanRestartElevated));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private string? _adminStatus;
    public string? AdminStatus { get => _adminStatus; private set => Set(ref _adminStatus, value); }

    public bool IsElevatedNow => WindowActions.IsSelfElevated;

    public bool CanRestartElevated => Settings.RunAsAdmin && !WindowActions.IsSelfElevated;

    public ICommand RestartElevatedCommand { get; } = new RelayCommand(() =>
    {
        if (AdminService.StartElevatedNow()) App.Quit();
    });

    public bool DebugLogging
    {
        get => string.Equals(Settings.LogLevel, "Debug", StringComparison.OrdinalIgnoreCase);
        set => Update(s => s.LogLevel = value ? "Debug" : "Info", nameof(DebugLogging));
    }

    public static IReadOnlyList<string> Swatches { get; } =
        ["#2E2E30", "#323236", "#2C2C2E", "#1C1C1E", "#1E1E1E", "#3A3A3C", "#1F2A38", "#F2F2F5"];

    public string ColorText
    {
        get => Settings.BackgroundColor ?? ThemeService.ToHex(App.Theme.BaseColor);
        set
        {
            if (ThemeService.TryParseColor(value) is Color c) ApplyColor(ThemeService.ToHex(c));
            else OnPropertyChanged();
        }
    }

    public bool IsCustomColor => Settings.Theme == "Custom";

    public string ColorStatus
    {
        get => _colorStatus;
        private set => Set(ref _colorStatus, value);
    }

    public double OpacityPercent
    {
        get => Math.Round(Settings.BackgroundOpacity * 100);
        set => Update(s => s.BackgroundOpacity = Math.Clamp(value, 0, 100) / 100.0, nameof(OpacityPercent));
    }

    public bool Blur { get => Settings.Blur; set => Update(s => s.Blur = value, nameof(Blur)); }

    public string BlurNote => App.Theme.TransparencyEnabled
        ? ""
        : "Windows “Transparency effects” is off, so Skyline Shell draws a translucent solid instead of blur.";

    public ICommand SetColorCommand { get; }
    public ICommand ResetColorCommand { get; }
    public ICommand PickColorCommand { get; }
    public ICommand MatchTerminalCommand { get; }

    /// <summary>A swatch, typed or picked colour selects the Custom theme; Reset goes back to following Windows.</summary>
    private void ApplyColor(string? hex)
    {
        App.Settings.Update(s =>
        {
            s.BackgroundColor = hex;
            s.Theme = hex is null ? "System" : "Custom";
        });
        ColorStatus = hex is null ? "Following the Windows theme with the default graphite / light grey." : "";
        OnThemePropertiesChanged();
    }

    /// <summary>The standard Windows colour dialog (comdlg32), no extra dependency.</summary>
    private void PickColor(System.Windows.Window? owner)
    {
        var current = App.Theme.BaseColor;
        IntPtr custom = System.Runtime.InteropServices.Marshal.AllocHGlobal(16 * 4);
        try
        {
            for (int i = 0; i < 16; i++) System.Runtime.InteropServices.Marshal.WriteInt32(custom, i * 4, 0xFFFFFF);
            var cc = new NativeMethods.CHOOSECOLOR
            {
                lStructSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.CHOOSECOLOR>(),
                hwndOwner = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle,
                rgbResult = current.R | current.G << 8 | current.B << 16,
                lpCustColors = custom,
                Flags = NativeMethods.CC_RGBINIT | NativeMethods.CC_FULLOPEN,
            };
            if (NativeMethods.ChooseColor(ref cc))
                ApplyColor(ThemeService.ToHex(Color.FromRgb((byte)cc.rgbResult, (byte)(cc.rgbResult >> 8), (byte)(cc.rgbResult >> 16))));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(custom);
        }
    }

    // ---------------- Menu bar items ----------------

    public bool ShowActiveApp { get => Settings.ShowActiveApp; set => Update(s => s.ShowActiveApp = value, nameof(ShowActiveApp)); }
    public bool ShowAppMenus { get => Settings.ShowAppMenus; set => Update(s => s.ShowAppMenus = value, nameof(ShowAppMenus)); }
    public bool ShowQuickLaunch { get => Settings.ShowQuickLaunch; set => Update(s => s.ShowQuickLaunch = value, nameof(ShowQuickLaunch)); }
    public bool ShowSpotlight { get => Settings.ShowSpotlight; set => Update(s => s.ShowSpotlight = value, nameof(ShowSpotlight)); }
    public bool ShowKeyboardLayout { get => Settings.ShowKeyboardLayout; set => Update(s => s.ShowKeyboardLayout = value, nameof(ShowKeyboardLayout)); }
    public bool ShowWifi { get => Settings.ShowWifi; set => Update(s => s.ShowWifi = value, nameof(ShowWifi)); }
    public bool ShowBluetooth { get => Settings.ShowBluetooth; set => Update(s => s.ShowBluetooth = value, nameof(ShowBluetooth)); }
    public bool ShowSound { get => Settings.ShowSound; set => Update(s => s.ShowSound = value, nameof(ShowSound)); }
    public bool ShowBrightness { get => Settings.ShowBrightness; set => Update(s => s.ShowBrightness = value, nameof(ShowBrightness)); }
    public bool ShowBattery { get => Settings.ShowBattery; set => Update(s => s.ShowBattery = value, nameof(ShowBattery)); }
    public double MenuBarIconSize { get => Settings.MenuBarIconSize; set => Update(s => s.MenuBarIconSize = Math.Round(Math.Clamp(value, 12, 22)), nameof(MenuBarIconSize)); }
    public bool ShowBatteryPercentage { get => Settings.ShowBatteryPercentage; set => Update(s => s.ShowBatteryPercentage = value, nameof(ShowBatteryPercentage)); }
    public bool ShowControlCenter { get => Settings.ShowControlCenter; set => Update(s => s.ShowControlCenter = value, nameof(ShowControlCenter)); }
    public bool ShowNowPlaying { get => Settings.ShowNowPlaying; set => Update(s => s.ShowNowPlaying = value, nameof(ShowNowPlaying)); }
    public bool ShowClock { get => Settings.ShowClock; set => Update(s => s.ShowClock = value, nameof(ShowClock)); }

    public bool BrightnessSupported => App.Brightness.Supported == true;
    public bool BatteryPresent => App.Battery.HasBattery;
    public bool WifiPresent => App.Wifi.HasAdapter;

    // ---------------- Tray ----------------

    public bool HostTray { get => Settings.HostTray; set => Update(s => s.HostTray = value, nameof(HostTray)); }

    public bool NewIconsShow
    {
        get => Settings.TrayNewIconMode == TrayModes.Show;
        set { if (value) SetNewIconMode(TrayModes.Show); }
    }

    public bool NewIconsOverflow
    {
        get => Settings.TrayNewIconMode is not (TrayModes.Show or TrayModes.LikeWindows);
        set { if (value) SetNewIconMode(TrayModes.Overflow); }
    }

    public bool NewIconsLikeWindows
    {
        get => Settings.TrayNewIconMode == TrayModes.LikeWindows;
        set { if (value) SetNewIconMode(TrayModes.LikeWindows); }
    }

    private void SetNewIconMode(string mode)
    {
        App.Settings.Update(s => s.TrayNewIconMode = mode);
        OnPropertyChanged(nameof(NewIconsShow));
        OnPropertyChanged(nameof(NewIconsOverflow));
        OnPropertyChanged(nameof(NewIconsLikeWindows));
    }

    public string TraySearch
    {
        get => _traySearch;
        set
        {
            if (Set(ref _traySearch, value)) RefreshTray();
        }
    }

    public ObservableCollection<TrayItemRow> TrayRows { get; } = [];
    public bool HasTrayRows => TrayRows.Count > 0;
    public ICommand ResetTrayCommand { get; }
    public ICommand ConfirmResetTrayCommand { get; }
    public ICommand CancelResetTrayCommand { get; }
    public ICommand RefreshTrayCommand { get; }

    private bool _showResetConfirm;

    /// <summary>"Reset all" asks first, saying exactly what it resets.</summary>
    public bool ShowResetConfirm { get => _showResetConfirm; set => Set(ref _showResetConfirm, value); }

    private string _trayStatus = "";
    public string TrayStatus { get => _trayStatus; private set => Set(ref _trayStatus, value); }

    /// <summary>Shows a status line, then the icon count once the apps had time to answer.</summary>
    private void ShowTrayStatusLater(string message)
    {
        TrayStatus = message;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            int count = App.TrayHost.Icons.Count;
            TrayStatus = $"{message} {count} icon{(count == 1 ? "" : "s")} registered now.";
            RefreshTray();
        };
        timer.Start();
    }

    private void RefreshTray()
    {
        var live = App.TrayHost.Icons.ToDictionary(i => i.SettingsKey, i => i);
        string q = _traySearch.Trim();
        TrayRows.Clear();
        foreach (var setting in Settings.TrayItems.OrderBy(i => i.Order))
        {
            if (q.Length > 0 && !setting.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !setting.ExePath.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            TrayRows.Add(new TrayItemRow(setting, live.GetValueOrDefault(setting.Key)));
        }
        OnPropertyChanged(nameof(HasTrayRows));
    }

    /// <summary>Drag handle reordering on the Tray page.</summary>
    public void MoveTrayRow(TrayItemRow row, TrayItemRow? before)
    {
        App.Settings.Update(s =>
        {
            var order = s.TrayItems.OrderBy(i => i.Order).Where(i => i != row.Setting).ToList();
            int index = before is null ? order.Count : Math.Max(0, order.IndexOf(before.Setting));
            order.Insert(index, row.Setting);
            for (int i = 0; i < order.Count; i++) order[i].Order = i;
        });
        RefreshTray();
    }

    public void Detach()
    {
        App.TrayHost.Changed -= OnTrayChanged;
        UpdateService.Changed -= OnUpdateChanged;
    }

    // ---------------- Updates ----------------

    private const string ReleaseNotesUrl = "https://when-dev.github.io/skyline-shell/#changelog";

    public bool UpdateAutomatic { get => Settings.UpdateMode == "Automatic"; set { if (value) SetUpdateMode("Automatic"); } }
    public bool UpdateAsk { get => Settings.UpdateMode is not ("Automatic" or "Off"); set { if (value) SetUpdateMode("Ask"); } }
    public bool UpdateOff { get => Settings.UpdateMode == "Off"; set { if (value) SetUpdateMode("Off"); } }

    private void SetUpdateMode(string mode)
    {
        App.Settings.Update(s => s.UpdateMode = mode);
        OnPropertyChanged(nameof(UpdateAutomatic));
        OnPropertyChanged(nameof(UpdateAsk));
        OnPropertyChanged(nameof(UpdateOff));
    }

    public string VersionText => $"Version {UpdateVersion.Current}";

    public string LastCheckText => Settings.LastUpdateCheckUtc is { } at
        ? "Last checked " + at.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)
        : "Not checked yet";

    public string UpdateStatus => UpdateService.Message;
    public bool UpdateBusy => UpdateService.State is UpdateService.UpdateState.Checking or UpdateService.UpdateState.Downloading;
    public bool CanCheckForUpdates => !UpdateBusy;
    public bool UpdateAvailable => UpdateService.State == UpdateService.UpdateState.Available && UpdateService.Available != null;
    public string InstallUpdateText => UpdateService.IsInstalledCopy ? $"Install {UpdateService.Available?.Version}" : "Download";

    public ICommand CheckForUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public ICommand ReleaseNotesCommand { get; }

    private void OnUpdateChanged()
    {
        OnPropertyChanged(nameof(UpdateStatus));
        OnPropertyChanged(nameof(UpdateBusy));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(UpdateAvailable));
        OnPropertyChanged(nameof(InstallUpdateText));
        OnPropertyChanged(nameof(LastCheckText));
    }

    // ---------------- Quick launch ----------------

    public ObservableCollection<LauncherRow> Launchers { get; } = [];

    public ICommand AddLauncherCommand { get; }
    public ICommand RemoveLauncherCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand BrowseIconCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public string SettingsPath => Path.Combine(Log.Folder, "settings.json");

    private void SaveLaunchers() => App.Settings.Update(s => s.Launchers = Launchers.Select(r => r.ToItem()).ToList());
}
