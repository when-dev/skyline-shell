using System.Collections.ObjectModel;
using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;
using Windows.Devices.Radios;

namespace SkylineShell.ViewModels;

/// <summary>
/// macOS-style Control Center. Tiles for features this machine lacks are hidden. Detail pages
/// (Wi-Fi networks, Bluetooth devices, Now Playing) slide in place of the tiles.
/// </summary>
public sealed class ControlCenterViewModel : ObservableObject, IDisposable
{
    private readonly WifiService _wifi = App.Wifi;
    private Radio? _bluetooth;
    private object? _detail;
    private bool _showDevices;
    private bool _nightLight;
    private bool _disposed;

    public ControlCenterViewModel()
    {
        Sound = new SoundViewModel();
        NowPlaying = new NowPlayingViewModel(trackProgress: true);
        if (App.Brightness.Supported == true) Display = new BrightnessViewModel();
        NightLightSupported = NightLightService.IsOn() is not null;
        _nightLight = NightLightService.IsOn() == true;
        BuildTiles();
        KeepAwakeService.Changed += OnKeepAwakeChanged;

        ShowWifiCommand = new RelayCommand(() => ShowDetail(new WifiViewModel(), "Wi-Fi"));
        ShowBluetoothCommand = new RelayCommand(() => ShowDetail(new BluetoothViewModel(), "Bluetooth"));
        ShowMediaCommand = new RelayCommand(() =>
        {
            if (NowPlaying.HasSession) ShowDetail(NowPlaying, "Now Playing");
        });
        ToggleDevicesCommand = new RelayCommand(() => ShowDevices = !ShowDevices);
        BackCommand = new RelayCommand(() => ShowDetail(null, ""));
        SettingsCommand = new RelayCommand(() =>
        {
            PanelHost.Instance.Close();
            SystemActions.OpenSettings();
        });

        _wifi.StateChanged += OnWifiChanged;
        _ = LoadBluetoothAsync();
    }

    public SoundViewModel Sound { get; }
    public NowPlayingViewModel NowPlaying { get; }
    public BrightnessViewModel? Display { get; }
    public bool ShowDisplay => Display != null;

    // ---------------- tiles (Preferences > Control Center decides which, and their order) ----------------

    /// <summary>A grid or full-width item; its key picks the template ("radio", "small", "display", "sound", "nowplaying").</summary>
    public sealed record Slot(string Key, object Content);

    /// <summary>The toggle grid: the Wi-Fi/Bluetooth tile (2×2) and the small tiles, in the user's order.</summary>
    public ObservableCollection<Slot> GridTiles { get; } = [];

    /// <summary>Display, Sound and Now Playing, in the user's order, below the grid.</summary>
    public ObservableCollection<Slot> WideTiles { get; } = [];

    private readonly Dictionary<string, SmallTile> _small = [];
    private bool _showWifiRow, _showBluetoothRow;

    private void BuildTiles()
    {
        bool radioAdded = false;
        foreach (string id in ControlCenterTileCatalog.Shown)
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
            if (!supported) continue; // unsupported on this PC: hidden automatically
            switch (info.Kind)
            {
                case "radio":
                    if (id == "wifi") _showWifiRow = true;
                    else _showBluetoothRow = true;
                    if (!radioAdded) GridTiles.Add(new Slot("radio", this));
                    radioAdded = true;
                    break;
                case "wide":
                    if (id == "display" && Display is null) break;
                    WideTiles.Add(new Slot(id, this));
                    break;
                default:
                    if (CreateSmall(info) is { } tile)
                    {
                        _small[id] = tile;
                        GridTiles.Add(new Slot("small", tile));
                    }
                    break;
            }
        }
        Log.Trace($"Control Center tiles: {string.Join(", ", GridTiles.Select(t => t.Content is SmallTile s ? s.Id : t.Key))} | {string.Join(", ", WideTiles.Select(t => t.Key))}");
    }

    private static void OnOffSubtitle(SmallTile tile) => tile.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(SmallTile.IsOn)) tile.Subtitle = tile.IsOn ? "On" : "Off";
    };

    private SmallTile? CreateSmall(ControlCenterTileCatalog.Info info)
    {
        switch (info.Id)
        {
            case "nightlight":
            {
                var tile = new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph, IsToggle = true,
                    Toggle = on =>
                    {
                        if (NightLightService.Set(on)) _nightLight = on;
                        return _nightLight;
                    },
                };
                tile.Reflect(_nightLight, _nightLight ? "On" : "Off");
                OnOffSubtitle(tile);
                return tile;
            }
            case "darkmode":
            {
                var tile = new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph, IsToggle = true,
                    Toggle = on =>
                    {
                        WindowsThemeService.SetDark(on);
                        _windowsDark = WindowsThemeService.IsDark;
                        return _windowsDark;
                    },
                };
                tile.Reflect(_windowsDark, _windowsDark ? "On" : "Off");
                OnOffSubtitle(tile);
                return tile;
            }
            case "keepawake":
            {
                var tile = new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph, IsToggle = true,
                    Toggle = on =>
                    {
                        if (on) KeepAwakeService.Start(null);
                        else KeepAwakeService.Stop();
                        return KeepAwakeService.IsOn;
                    },
                    Detail = new RelayCommand(() => ShowDetail(new KeepAwakeDetail(() => ShowDetail(null, "")), "Keep Awake")),
                };
                tile.Reflect(KeepAwakeService.IsOn, KeepAwakeService.Description);
                return tile;
            }
            case "screenshot":
                return new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph,
                    Action = new RelayCommand(() => ShowDetail(new ScreenshotDetail(), "Screenshot")),
                    Detail = new RelayCommand(() => ShowDetail(new ScreenshotDetail(), "Screenshot")),
                    Subtitle = "Selection, window…",
                };
            case "dnd":
                return new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph,
                    // Windows offers no supported switch for Do Not Disturb (see README): the tile opens its setting.
                    Action = new RelayCommand(() =>
                    {
                        PanelHost.Instance.Close();
                        SystemActions.OpenSettings("notifications");
                    }),
                    Subtitle = "Open settings",
                };
            case "airplane":
            {
                bool on = AirplaneMode.IsOn == true;
                var tile = new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph, IsToggle = true,
                    Toggle = want => AirplaneMode.Set(want) ? want : AirplaneMode.IsOn == true,
                };
                tile.Reflect(on, on ? "On" : "Off");
                OnOffSubtitle(tile);
                return tile;
            }
            case "hotspot":
            {
                bool on = MobileHotspot.IsOn;
                var tile = new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph, IsToggle = true,
                    Toggle = want =>
                    {
                        _ = SetHotspotAsync(want);
                        return want;
                    },
                };
                tile.Reflect(on, on ? "On" : "Off");
                return tile;
            }
            case "clipboard":
                return new SmallTile
                {
                    Id = info.Id, Title = info.Name, Glyph = info.Glyph,
                    Action = new RelayCommand(() => ShowDetail(new ClipboardDetail(), "Clipboard")),
                    Detail = new RelayCommand(() => ShowDetail(new ClipboardDetail(), "Clipboard")),
                    Subtitle = ClipboardHistory.Recent.Count == 0 ? "Empty" : $"{ClipboardHistory.Recent.Count} recent",
                };
            default:
                return null;
        }
    }

    private async Task SetHotspotAsync(bool on)
    {
        bool ok = await MobileHotspot.SetAsync(on);
        if (_small.TryGetValue("hotspot", out var tile)) tile.Reflect(MobileHotspot.IsOn, ok ? (MobileHotspot.IsOn ? "On" : "Off") : "Failed");
    }

    private void OnKeepAwakeChanged()
    {
        if (_small.TryGetValue("keepawake", out var tile)) tile.Reflect(KeepAwakeService.IsOn, KeepAwakeService.Description);
    }


    // Wi-Fi
    public bool ShowWifi => _wifi.HasAdapter && _showWifiRow;
    public bool WifiOn
    {
        get => _wifi.RadioOn;
        set
        {
            if (value != _wifi.RadioOn) _ = SetRadioAsync(RadioKind.WiFi, value);
        }
    }
    public string WifiSubtitle => !_wifi.RadioOn ? "Off" : _wifi.Connected ? _wifi.Ssid ?? "Connected" : "Not Connected";
    public string WifiGlyph => _wifi.Connected ? BarViewModel.WifiGlyphFor(_wifi.Signal) : BarViewModel.WifiFull;

    // Bluetooth
    /// <summary>Until the radio lookup has answered the row is assumed present, so the tile does not change height on open.</summary>
    public bool ShowBluetooth => _showBluetoothRow && (_bluetooth != null || !_bluetoothLooked);

    private bool _bluetoothLooked;

    /// <summary>
    /// Rows in the Wi-Fi + Bluetooth tile (0 hides it): its grid row span, so it is always exactly as tall as the tiles
    /// beside it (two rows: two stacked small tiles; one row: one).
    /// </summary>
    public int RadioRows => (ShowWifi ? 1 : 0) + (ShowBluetooth ? 1 : 0);
    public bool BothRadios => RadioRows == 2;
    public bool BluetoothOn
    {
        get => _bluetooth?.State == RadioState.On;
        set
        {
            if (value != BluetoothOn) _ = SetRadioAsync(RadioKind.Bluetooth, value);
        }
    }
    public string BluetoothSubtitle => BluetoothOn ? "On" : "Off";

    // Night light (Do not disturb cannot be switched by desktop apps, see README)
    public bool NightLightSupported { get; }
    public bool NightLightOn
    {
        get => _nightLight;
        set
        {
            if (value != _nightLight && NightLightService.Set(value)) _nightLight = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NightLightSubtitle));
        }
    }
    public string NightLightSubtitle => _nightLight ? "On" : "Off";

    // Dark mode: the Windows app and system theme (not Skyline Shell's own bar/dock theme)
    private bool _windowsDark = WindowsThemeService.IsDark;

    public bool WindowsDarkMode
    {
        get => _windowsDark;
        set
        {
            if (value != _windowsDark)
            {
                WindowsThemeService.SetDark(value);
                _windowsDark = WindowsThemeService.IsDark;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(WindowsDarkModeSubtitle));
        }
    }

    public string WindowsDarkModeSubtitle => _windowsDark ? "On" : "Off";

    /// <summary>The right-hand column of the first row (Night Light, Dark mode).</summary>
    public bool ShowSideTiles => true;

    public bool ShowDevices
    {
        get => _showDevices;
        set => Set(ref _showDevices, value);
    }

    public object? Detail
    {
        get => _detail;
        private set
        {
            Set(ref _detail, value);
            OnPropertyChanged(nameof(IsMain));
        }
    }

    public bool IsMain => _detail is null;
    public string DetailTitle { get; private set; } = "";

    public ICommand ShowWifiCommand { get; }
    public ICommand ShowBluetoothCommand { get; }
    public ICommand ShowMediaCommand { get; }
    public ICommand ToggleDevicesCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand SettingsCommand { get; }

    private void ShowDetail(object? detail, string title)
    {
        if (_detail is IDisposable old && !ReferenceEquals(old, NowPlaying)) old.Dispose();
        DetailTitle = title;
        OnPropertyChanged(nameof(DetailTitle));
        Detail = detail;
    }

    private async Task SetRadioAsync(RadioKind kind, bool on)
    {
        await BluetoothService.SetRadioAsync(kind, on);
        if (kind == RadioKind.WiFi) _wifi.Refresh();
        OnWifiChanged();
        OnBluetoothChanged();
    }

    private async Task LoadBluetoothAsync()
    {
        var radio = await BluetoothService.GetRadioAsync(RadioKind.Bluetooth);
        if (_disposed) return;
        _bluetooth = radio;
        _bluetoothLooked = true;
        if (radio != null) radio.StateChanged += OnRadioStateChanged;
        OnPropertyChanged(nameof(ShowBluetooth));
        OnBluetoothChanged();
    }

    private void OnRadioStateChanged(Radio sender, object args) => App.Current.Dispatcher.BeginInvoke(OnBluetoothChanged);

    private void OnBluetoothChanged()
    {
        OnPropertyChanged(nameof(ShowBluetooth));
        OnPropertyChanged(nameof(RadioRows));
        OnPropertyChanged(nameof(BothRadios));
        OnPropertyChanged(nameof(BluetoothOn));
        OnPropertyChanged(nameof(BluetoothSubtitle));
    }

    private void OnWifiChanged()
    {
        OnPropertyChanged(nameof(WifiOn));
        OnPropertyChanged(nameof(WifiSubtitle));
        OnPropertyChanged(nameof(WifiGlyph));
    }

    public void Dispose()
    {
        _disposed = true;
        _wifi.StateChanged -= OnWifiChanged;
        KeepAwakeService.Changed -= OnKeepAwakeChanged;
        if (_bluetooth != null) _bluetooth.StateChanged -= OnRadioStateChanged;
        _bluetooth = null;
        if (_detail is IDisposable d && !ReferenceEquals(d, NowPlaying)) d.Dispose();
        Sound.Dispose();
        NowPlaying.Dispose();
    }
}
