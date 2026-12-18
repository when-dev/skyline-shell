using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;
using Windows.Devices.Radios;

namespace SkylineShell.ViewModels;

public sealed class BluetoothDeviceItem(BluetoothDeviceInfo device, ICommand open)
{
    public string Name => device.Name;
    public bool Connected => device.Connected;
    public string Glyph { get; } = GlyphFor(device.Name);
    public ICommand OpenCommand { get; } = open;

    private static string GlyphFor(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("mouse")) return "";
        if (n.Contains("keyboard")) return "";
        if (n.Contains("phone") || n.Contains("galaxy") || n.Contains("pixel")) return "";
        if (n.Contains("speaker") || n.Contains("soundbar")) return "";
        if (new[] { "bud", "head", "ear", "pods", "wh-", "wf-", "jbl", "audio", "sound", "beats" }.Any(n.Contains)) return "";
        if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("xbox")) return "";
        return "";
    }
}

public sealed class BluetoothViewModel : ObservableObject, IDisposable
{
    private Radio? _radio;
    private IReadOnlyList<BluetoothDeviceItem> _devices = [];
    private bool _enabled;
    private bool _available = true;
    private bool _switching;
    private bool _disposed;
    private string? _status = "Loading…";

    public BluetoothViewModel()
    {
        SettingsCommand = new RelayCommand(OpenSettings);
        _ = LoadAsync();
    }

    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_switching || !Set(ref _enabled, value)) return;
            _ = SwitchAsync(value);
        }
    }

    public bool Available
    {
        get => _available;
        private set => Set(ref _available, value);
    }

    public IReadOnlyList<BluetoothDeviceItem> Devices
    {
        get => _devices;
        private set
        {
            Set(ref _devices, value);
            OnPropertyChanged(nameof(HasDevices));
        }
    }

    public bool HasDevices => _devices.Count > 0;

    public string? Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public ICommand SettingsCommand { get; }

    private async Task LoadAsync()
    {
        _radio = await BluetoothService.GetRadioAsync(RadioKind.Bluetooth);
        if (_disposed) return;
        if (_radio is null)
        {
            Available = false;
            Status = "Bluetooth is not available";
            return;
        }
        _radio.StateChanged += OnRadioStateChanged;
        Set(ref _enabled, _radio.State == RadioState.On, nameof(IsEnabled));
        await LoadDevicesAsync();
    }

    private async Task LoadDevicesAsync()
    {
        if (!_enabled)
        {
            Devices = [];
            Status = null;
            return;
        }
        var devices = await BluetoothService.GetPairedDevicesAsync();
        if (_disposed) return;
        var open = new RelayCommand(OpenSettings);
        Devices = devices.Select(d => new BluetoothDeviceItem(d, open)).ToList();
        Status = devices.Count == 0 ? "No paired devices" : null;
    }

    private async Task SwitchAsync(bool on)
    {
        _switching = true;
        Status = on ? "Turning on…" : "Turning off…";
        bool ok = await BluetoothService.SetRadioAsync(RadioKind.Bluetooth, on);
        _switching = false;
        if (_disposed) return;
        if (!ok)
        {
            Status = "Couldn't change Bluetooth. Use Bluetooth Settings.";
            Set(ref _enabled, _radio?.State == RadioState.On, nameof(IsEnabled));
            return;
        }
        Status = on ? "Loading…" : null;
        await LoadDevicesAsync();
    }

    // Raised on a WinRT thread.
    private void OnRadioStateChanged(Radio sender, object args) =>
        App.Current.Dispatcher.BeginInvoke(async () =>
        {
            if (_disposed || _switching) return;
            Set(ref _enabled, sender.State == RadioState.On, nameof(IsEnabled));
            await LoadDevicesAsync();
        });

    private static void OpenSettings()
    {
        PanelHost.Instance.Close();
        SystemActions.OpenSettings("bluetooth");
    }

    public void Dispose()
    {
        _disposed = true;
        if (_radio != null) _radio.StateChanged -= OnRadioStateChanged;
        _radio = null;
    }
}
