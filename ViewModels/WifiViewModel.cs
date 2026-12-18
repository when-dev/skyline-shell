using System.Windows.Input;
using System.Windows.Threading;
using SkylineShell.Services;
using SkylineShell.Views;
using Windows.Devices.Radios;

namespace SkylineShell.ViewModels;

public sealed class WifiNetworkItem(WifiNetwork network, ICommand connect)
{
    public WifiNetwork Network { get; } = network;
    public string Ssid => Network.Ssid;
    public bool Connected => Network.Connected;
    public bool Secured => Network.Secured;
    public string Glyph => BarViewModel.WifiGlyphFor(Network.Signal);
    public ICommand ConnectCommand { get; } = connect;
}

public sealed class WifiViewModel : ObservableObject, IDisposable
{
    private readonly WifiService _wifi = App.Wifi;
    private readonly DispatcherTimer _rescan;
    private IReadOnlyList<WifiNetworkItem> _known = [];
    private IReadOnlyList<WifiNetworkItem> _other = [];
    private bool _enabled;
    private bool _switching;
    private bool _locationDenied;
    private string? _status;

    public WifiViewModel()
    {
        ConnectCommand = new RelayCommand(p => Connect(p as WifiNetworkItem));
        SettingsCommand = new RelayCommand(() => OpenAndClose("ms-settings:network-wifi"));
        LocationSettingsCommand = new RelayCommand(() => OpenAndClose("ms-settings:privacy-location"));

        _wifi.StateChanged += OnStateChanged;
        _wifi.ScanCompleted += LoadNetworks;

        // Rescan only while the panel is open.
        _rescan = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _rescan.Tick += (_, _) => _wifi.RequestScan();

        _enabled = _wifi.RadioOn;
        LoadNetworks();
        _wifi.RequestScan();
        _rescan.Start();
    }

    public bool HasAdapter => _wifi.HasAdapter;

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_switching || !Set(ref _enabled, value)) return;
            _ = SwitchAsync(value);
        }
    }

    public IReadOnlyList<WifiNetworkItem> KnownNetworks
    {
        get => _known;
        private set
        {
            Set(ref _known, value);
            OnPropertyChanged(nameof(HasKnown));
        }
    }

    public IReadOnlyList<WifiNetworkItem> OtherNetworks
    {
        get => _other;
        private set
        {
            Set(ref _other, value);
            OnPropertyChanged(nameof(HasOther));
        }
    }

    public bool HasKnown => _known.Count > 0;
    public bool HasOther => _other.Count > 0;

    public bool LocationDenied
    {
        get => _locationDenied;
        private set => Set(ref _locationDenied, value);
    }

    public string? Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ICommand ConnectCommand { get; }
    public ICommand SettingsCommand { get; }
    public ICommand LocationSettingsCommand { get; }

    private async Task SwitchAsync(bool on)
    {
        _switching = true;
        Status = on ? "Turning on…" : "Turning off…";
        bool ok = await BluetoothService.SetRadioAsync(RadioKind.WiFi, on);
        _switching = false;
        if (!ok)
        {
            Status = "Couldn't change Wi-Fi. Use Wi-Fi Settings.";
            Set(ref _enabled, _wifi.RadioOn, nameof(IsEnabled));
            return;
        }
        Status = null;
        _wifi.Refresh();
        if (on) _wifi.RequestScan();
    }

    private void OnStateChanged()
    {
        if (!_switching) Set(ref _enabled, _wifi.RadioOn, nameof(IsEnabled));
        LoadNetworks();
    }

    private void LoadNetworks()
    {
        if (!_wifi.HasAdapter)
        {
            Status = "No Wi-Fi adapter found";
            KnownNetworks = OtherNetworks = [];
            return;
        }
        if (!_wifi.RadioOn)
        {
            if (!_switching) Status = null;
            KnownNetworks = OtherNetworks = [];
            return;
        }

        var networks = _wifi.GetNetworks(out bool denied);
        LocationDenied = denied;
        var items = networks.Select(n => new WifiNetworkItem(n, ConnectCommand)).ToList();
        KnownNetworks = items.Where(i => i.Connected || i.Network.ProfileName != null).ToList();
        OtherNetworks = items.Where(i => !i.Connected && i.Network.ProfileName == null).ToList();
        if (!_switching) Status = items.Count == 0 && !denied ? "Searching…" : null;
    }

    private void Connect(WifiNetworkItem? item)
    {
        if (item is null || item.Connected) return;
        if (item.Network.ProfileName is { } profile && _wifi.Connect(profile))
        {
            Status = $"Connecting to {item.Ssid}…";
            return;
        }
        // Unknown network: let Windows ask for the password.
        OpenAndClose("ms-availablenetworks:");
    }

    private static void OpenAndClose(string target)
    {
        PanelHost.Instance.Close();
        SystemActions.Open(target);
    }

    public void Dispose()
    {
        _rescan.Stop();
        _wifi.StateChanged -= OnStateChanged;
        _wifi.ScanCompleted -= LoadNetworks;
    }
}
