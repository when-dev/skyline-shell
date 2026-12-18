using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;

namespace SkylineShell.ViewModels;

/// <summary>State shown in the menu bar itself. Updated from service events; the only timer is the minute-aligned clock.</summary>
public sealed class BarViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherTimer _clockTimer = new(DispatcherPriority.Normal);
    private readonly DispatcherTimer _menuDebounce = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Dictionary<IntPtr, List<string>?> _automationMenus = [];
    private NowPlayingViewModel? _nowPlaying;
    private string _activeApp = "";
    private string _clockText = "";
    private MenuBarState _menuState = new();
    private IReadOnlyList<string> _menuTitles = [];

    internal BarViewModel()
    {
        LaunchCommand = new RelayCommand(p =>
        {
            if (p is LauncherItem item) SystemActions.Open(item.Command, item.Arguments);
        });

        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clockTimer.Start();

        _menuDebounce.Tick += (_, _) =>
        {
            _menuDebounce.Stop();
            _ = UpdateMenusAsync();
        };

        Tray = new TrayViewModel();
        App.ActiveWindow.Changed += OnActiveWindowChanged;
        App.Audio.VolumeChanged += OnVolumeChanged;
        App.Wifi.StateChanged += OnWifiChanged;
        App.Battery.Changed += OnBatteryChanged;
        App.Brightness.SupportChanged += ApplySettings;
        App.KeyboardLayout.Changed += OnLayoutChanged;
        App.Settings.Changed += OnSettingsChanged;
        KeepAwakeService.Changed += OnKeepAwakeChanged;
        ApplySettings();
        OnActiveWindowChanged();
        OnVolumeChanged();
        OnWifiChanged();
        OnBatteryChanged();
        OnLayoutChanged();
    }

    public TrayViewModel Tray { get; }

    /// <summary>Keep Awake is on: a small lightbulb in the bar (click opens the Control Center).</summary>
    public bool KeepAwakeOn => KeepAwakeService.IsOn;
    public string KeepAwakeToolTip => KeepAwakeService.Until is { } until ? $"Keep Awake until {until:HH:mm}" : "Keep Awake is on";

    private void OnKeepAwakeChanged()
    {
        OnPropertyChanged(nameof(KeepAwakeOn));
        OnPropertyChanged(nameof(KeepAwakeToolTip));
    }
    public ObservableCollection<LauncherItem> Launchers { get; } = [];
    public ICommand LaunchCommand { get; }

    public string ActiveApp
    {
        get => _activeApp;
        private set => Set(ref _activeApp, value);
    }

    public string ClockText
    {
        get => _clockText;
        private set => Set(ref _clockText, value);
    }

    public MenuBarState MenuState => _menuState;

    public IReadOnlyList<string> MenuTitles
    {
        get => _menuTitles;
        private set => Set(ref _menuTitles, value);
    }

    public NowPlayingViewModel? NowPlaying
    {
        get => _nowPlaying;
        private set => Set(ref _nowPlaying, value);
    }

    // Visibility (settings × hardware support)
    private bool _showActiveApp, _showAppMenus, _showQuickLaunch, _showNowPlaying, _showKeyboardLayout, _showSpotlight,
        _showControlCenter, _showWifi, _showBluetooth, _showSound, _showBrightness, _showBattery, _showBatteryPercent, _showClock;
    public bool ShowActiveApp { get => _showActiveApp; private set => Set(ref _showActiveApp, value); }
    public bool ShowAppMenus { get => _showAppMenus; private set => Set(ref _showAppMenus, value); }
    public bool ShowQuickLaunch { get => _showQuickLaunch; private set => Set(ref _showQuickLaunch, value); }
    public bool ShowNowPlaying { get => _showNowPlaying; private set => Set(ref _showNowPlaying, value); }
    public bool ShowKeyboardLayout { get => _showKeyboardLayout; private set => Set(ref _showKeyboardLayout, value); }
    public bool ShowSpotlight { get => _showSpotlight; private set => Set(ref _showSpotlight, value); }
    public bool ShowControlCenter { get => _showControlCenter; private set => Set(ref _showControlCenter, value); }
    public bool ShowWifi { get => _showWifi; private set => Set(ref _showWifi, value); }
    public bool ShowBluetooth { get => _showBluetooth; private set => Set(ref _showBluetooth, value); }
    public bool ShowSound { get => _showSound; private set => Set(ref _showSound, value); }
    public bool ShowBrightness { get => _showBrightness; private set => Set(ref _showBrightness, value); }
    public bool ShowBattery { get => _showBattery; private set => Set(ref _showBattery, value); }
    public bool ShowBatteryPercent { get => _showBatteryPercent; private set => Set(ref _showBatteryPercent, value); }
    public bool ShowClock { get => _showClock; private set => Set(ref _showClock, value); }

    // Status icons
    private string _wifiGlyph = WifiFull, _volumeGlyph = "", _batteryGlyph = "", _batteryText = "";
    private string _wifiToolTip = "", _batteryToolTip = "", _layoutShort = "", _layoutLong = "";
    private bool _wifiConnected;
    public string WifiGlyph { get => _wifiGlyph; private set => Set(ref _wifiGlyph, value); }
    public bool WifiConnected { get => _wifiConnected; private set => Set(ref _wifiConnected, value); }
    public string WifiToolTip { get => _wifiToolTip; private set => Set(ref _wifiToolTip, value); }
    public string VolumeGlyph { get => _volumeGlyph; private set => Set(ref _volumeGlyph, value); }
    public string BatteryGlyph { get => _batteryGlyph; private set => Set(ref _batteryGlyph, value); }
    public string BatteryText { get => _batteryText; private set => Set(ref _batteryText, value); }
    public string BatteryToolTip { get => _batteryToolTip; private set => Set(ref _batteryToolTip, value); }
    public string LayoutShort { get => _layoutShort; private set => Set(ref _layoutShort, value); }
    public string LayoutLong { get => _layoutLong; private set => Set(ref _layoutLong, value); }

    public const string WifiFull = "";

    public static string WifiGlyphFor(int signal) => signal switch
    {
        >= 75 => WifiFull,
        >= 50 => "",
        >= 25 => "",
        _ => "",
    };

    internal static string VolumeGlyphFor(AudioService audio)
    {
        if (!audio.Available || audio.Muted) return "";
        return audio.Volume switch
        {
            <= 0.001f => "",
            < 0.34f => "",
            < 0.67f => "",
            _ => "",
        };
    }

    /// <summary>Horizontal battery glyphs: MobBattery0-10 (U+EBA0..U+EBAA), MobBatteryCharging0-10 (U+EBAB..U+EBB5).</summary>
    internal static string BatteryGlyphFor(BatteryService battery)
    {
        int level = (int)Math.Round(battery.Percent / 10.0);
        int baseCode = battery.Charging || battery.PluggedIn ? 0xEBAB : 0xEBA0;
        return ((char)(baseCode + Math.Clamp(level, 0, 10))).ToString();
    }

    public void UpdateClock()
    {
        var now = DateTime.Now;
        string format = App.Settings.Current.Use24HourClock ? "ddd d MMM  HH:mm" : "ddd d MMM  h:mm tt";
        ClockText = now.ToString(format, CultureInfo.InvariantCulture);
        // Fire just after the next minute boundary.
        _clockTimer.Interval = TimeSpan.FromMilliseconds(60_000 - (now.Second * 1000 + now.Millisecond) + 25);
    }

    private void OnActiveWindowChanged()
    {
        ActiveApp = App.ActiveWindow.IsDesktop ? "Desktop" : App.ActiveWindow.Current;
        _menuDebounce.Stop();
        _menuDebounce.Start();
    }

    /// <summary>Win32 menu bar → UI Automation MenuBar (cached per window) → honest generic menus.</summary>
    private async Task UpdateMenusAsync()
    {
        var state = AppMenus.Detect();
        SetMenus(state);
        if (state.Source != MenuSource.Generic || state.Blocked || !ShowAppMenus) return;

        var hwnd = state.Hwnd;
        if (!_automationMenus.TryGetValue(hwnd, out var titles))
        {
            var cls = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
            titles = MenuReader.CanUseAutomation(cls.ToString()) ? await MenuReader.GetAutomationTitlesAsync(hwnd) : null;
            if (_automationMenus.Count > 64) _automationMenus.Clear();
            _automationMenus[hwnd] = titles;
        }
        if (titles is null || App.ActiveWindow.Hwnd != hwnd) return;
        SetMenus(new MenuBarState
        {
            Source = MenuSource.Automation, Hwnd = hwnd, ProcessId = state.ProcessId, AppName = state.AppName, ExePath = state.ExePath,
            Titles = titles,
            ExtraTitles = titles.Contains("Window", StringComparer.OrdinalIgnoreCase) ? [] : ["Window"],
        });
    }

    private void SetMenus(MenuBarState state)
    {
        _menuState = state;
        var titles = state.Titles.Where(t => t.Length > 0).Concat(state.ExtraTitles).ToList();
        // Keep the existing bar items (and any open menu anchored to them) when nothing visible changed.
        if (!titles.SequenceEqual(_menuTitles)) MenuTitles = titles;
    }

    private void OnVolumeChanged() => VolumeGlyph = VolumeGlyphFor(App.Audio);

    private void OnWifiChanged()
    {
        var wifi = App.Wifi;
        WifiConnected = wifi.RadioOn && wifi.Connected;
        WifiGlyph = WifiConnected ? WifiGlyphFor(wifi.Signal) : WifiFull;
        WifiToolTip = !wifi.RadioOn ? "Wi-Fi: Off" : wifi.Connected ? $"Wi-Fi: {wifi.Ssid} ({wifi.Signal}%)" : "Wi-Fi: Not connected";
        ApplySettings();
    }

    private void OnBatteryChanged()
    {
        var battery = App.Battery;
        BatteryGlyph = BatteryGlyphFor(battery);
        BatteryText = $"{battery.Percent}%";
        BatteryToolTip = battery.Charging ? $"Battery {battery.Percent}% — charging" : battery.PluggedIn ? $"Battery {battery.Percent}% — plugged in" : $"Battery {battery.Percent}%";
        ApplySettings();
    }

    private void OnLayoutChanged()
    {
        LayoutShort = App.KeyboardLayout.ShortName;
        LayoutLong = App.KeyboardLayout.LongName + " — click to switch";
    }

    private void OnSettingsChanged()
    {
        ApplySettings();
        UpdateClock();
    }

    private void ApplySettings()
    {
        var s = App.Settings.Current;
        ShowActiveApp = s.ShowActiveApp;
        ShowAppMenus = s.ShowAppMenus;
        ShowQuickLaunch = s.ShowQuickLaunch;
        ShowKeyboardLayout = s.ShowKeyboardLayout;
        ShowSpotlight = s.ShowSpotlight;
        ShowControlCenter = s.ShowControlCenter;
        ShowWifi = s.ShowWifi && App.Wifi.HasAdapter;
        ShowBluetooth = s.ShowBluetooth;
        ShowSound = s.ShowSound;
        ShowBrightness = s.ShowBrightness && App.Brightness.Supported == true;
        ShowBattery = s.ShowBattery && App.Battery.HasBattery;
        ShowBatteryPercent = s.ShowBatteryPercentage;
        ShowClock = s.ShowClock;

        // The media session API is only kept alive when the bar item is on.
        if (s.ShowNowPlaying && NowPlaying is null) NowPlaying = new NowPlayingViewModel(trackProgress: false);
        else if (!s.ShowNowPlaying && NowPlaying is { } np)
        {
            NowPlaying = null;
            np.Dispose();
        }
        ShowNowPlaying = s.ShowNowPlaying;

        if (!Launchers.Select(l => (l.Name, l.Command, l.Arguments, l.Icon)).SequenceEqual(s.Launchers.Select(l => (l.Name, l.Command, l.Arguments, l.Icon))))
        {
            Launchers.Clear();
            foreach (var item in s.Launchers.Where(l => !string.IsNullOrWhiteSpace(l.Name) && !string.IsNullOrWhiteSpace(l.Command)))
                Launchers.Add(item);
        }
    }

    public void Dispose()
    {
        KeepAwakeService.Changed -= OnKeepAwakeChanged;
        _clockTimer.Stop();
        _menuDebounce.Stop();
        Tray.Dispose();
        NowPlaying?.Dispose();
        App.ActiveWindow.Changed -= OnActiveWindowChanged;
        App.Audio.VolumeChanged -= OnVolumeChanged;
        App.Wifi.StateChanged -= OnWifiChanged;
        App.Battery.Changed -= OnBatteryChanged;
        App.Brightness.SupportChanged -= ApplySettings;
        App.KeyboardLayout.Changed -= OnLayoutChanged;
        App.Settings.Changed -= OnSettingsChanged;
    }
}
