using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace SkylineShell.Services;

public sealed record BluetoothDeviceInfo(string Name, bool Connected);

/// <summary>
/// Radio on/off (Wi-Fi and Bluetooth) and paired Bluetooth devices via WinRT.
/// Only touched when a panel needs it, so the WinRT projection is not loaded at startup.
/// </summary>
internal static class BluetoothService
{
    private const string IsConnectedProperty = "System.Devices.Aep.IsConnected";

    public static async Task<Radio?> GetRadioAsync(RadioKind kind)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return null;
            var radios = await Radio.GetRadiosAsync();
            return radios.FirstOrDefault(r => r.Kind == kind);
        }
        catch (Exception ex)
        {
            Log.Error($"Querying the {kind} radio failed", ex);
            return null;
        }
    }

    public static async Task<bool> SetRadioAsync(RadioKind kind, bool on)
    {
        var radio = await GetRadioAsync(kind);
        if (radio is null) return false;
        try
        {
            return await radio.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Log.Error($"Switching the {kind} radio failed", ex);
            return false;
        }
    }

    public static async Task<List<BluetoothDeviceInfo>> GetPairedDevicesAsync()
    {
        var devices = new Dictionary<string, BluetoothDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        string[] properties = [IsConnectedProperty];
        foreach (var selector in new[]
                 {
                     BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                     BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                 })
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(selector, properties, DeviceInformationKind.AssociationEndpoint);
                foreach (var info in found)
                {
                    if (string.IsNullOrWhiteSpace(info.Name)) continue;
                    bool connected = info.Properties.TryGetValue(IsConnectedProperty, out var value) && value is true;
                    // The same device often shows up as both Classic and LE; keep the connected view.
                    if (!devices.TryGetValue(info.Name, out var existing) || (!existing.Connected && connected))
                        devices[info.Name] = new BluetoothDeviceInfo(info.Name, connected);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Enumerating Bluetooth devices failed", ex);
            }
        }
        return devices.Values.OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
