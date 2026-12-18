using System.Runtime.InteropServices;
using System.Windows.Threading;
using SkylineShell.Interop;

namespace SkylineShell.Services;

public sealed record WifiNetwork(string Ssid, string? ProfileName, int Signal, bool Secured, bool Connected);

/// <summary>
/// Wi-Fi state through the native WLAN API. Connection, radio and scan changes arrive as WLAN
/// notifications (no polling); signal-quality notifications are throttled.
/// </summary>
internal sealed class WifiService : IDisposable
{
    private static readonly TimeSpan SignalThrottle = TimeSpan.FromSeconds(30);

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private Wlan.WLAN_NOTIFICATION_CALLBACK? _callback;
    private IntPtr _handle;
    private Guid _interface;
    private DateTime _lastSignalUpdate;
    private bool _notifiedOnce;

    public WifiService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
        };
    }

    public bool HasAdapter { get; private set; }
    public bool RadioOn { get; private set; }
    public bool Connected { get; private set; }
    public string? Ssid { get; private set; }
    public int Signal { get; private set; }

    public event Action? StateChanged;
    public event Action? ScanCompleted;

    public void Start()
    {
        try
        {
            if (Wlan.WlanOpenHandle(2, IntPtr.Zero, out _, out _handle) != 0) return;
            FindInterface();
            _callback = OnNotification; // rooted for the lifetime of the registration
            Wlan.WlanRegisterNotification(_handle, Wlan.WLAN_NOTIFICATION_SOURCE_ACM | Wlan.WLAN_NOTIFICATION_SOURCE_MSM,
                true, _callback, IntPtr.Zero, IntPtr.Zero, out _);
            Refresh();
        }
        catch (DllNotFoundException)
        {
            // WLAN AutoConfig is not installed (e.g. Windows Server without the feature).
        }
        catch (Exception ex)
        {
            Log.Error("WLAN API is unavailable", ex);
        }
    }

    public void Refresh()
    {
        if (_handle == IntPtr.Zero) return;
        if (!HasAdapter) FindInterface();

        bool radioOn = false, connected = false;
        string? ssid = null;
        int signal = 0;
        if (HasAdapter)
        {
            if (Wlan.WlanQueryInterface(_handle, ref _interface, Wlan.OpcodeRadioState, IntPtr.Zero, out _, out var radio, out _) == 0)
            {
                // WLAN_RADIO_STATE: DWORD dwNumberOfPhys; WLAN_PHY_RADIO_STATE[] { DWORD index; software; hardware }
                int phys = Marshal.ReadInt32(radio);
                for (int i = 0; i < phys && !radioOn; i++)
                {
                    int software = Marshal.ReadInt32(radio, 4 + i * 12 + 4);
                    int hardware = Marshal.ReadInt32(radio, 4 + i * 12 + 8);
                    radioOn = software == 1 && hardware == 1;
                }
                Wlan.WlanFreeMemory(radio);
            }
            if (radioOn && Wlan.WlanQueryInterface(_handle, ref _interface, Wlan.OpcodeCurrentConnection, IntPtr.Zero, out _, out var data, out _) == 0)
            {
                var attributes = Marshal.PtrToStructure<Wlan.WLAN_CONNECTION_ATTRIBUTES>(data);
                Wlan.WlanFreeMemory(data);
                connected = attributes.State == 1; // wlan_interface_state_connected
                if (connected)
                {
                    ssid = attributes.Association.Ssid.ToText();
                    signal = (int)attributes.Association.SignalQuality;
                }
            }
        }

        Log.Trace($"Wi-Fi refresh: radio={radioOn} connected={connected} signal={signal}");
        // Only wake listeners when something visible changed (signal is shown in quarters).
        bool changed = radioOn != RadioOn || connected != Connected || ssid != Ssid || signal / 25 != Signal / 25;
        RadioOn = radioOn;
        Connected = connected;
        Ssid = ssid;
        Signal = signal;
        if (changed || !_notifiedOnce)
        {
            _notifiedOnce = true;
            StateChanged?.Invoke();
        }
    }

    public void RequestScan()
    {
        if (_handle != IntPtr.Zero && HasAdapter && RadioOn)
            Wlan.WlanScan(_handle, ref _interface, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Visible networks, one entry per SSID. accessDenied is set when location access is off (Windows 11 24H2+).</summary>
    public List<WifiNetwork> GetNetworks(out bool accessDenied)
    {
        accessDenied = false;
        var result = new Dictionary<string, WifiNetwork>();
        if (_handle == IntPtr.Zero || !HasAdapter || !RadioOn) return [];

        int error = Wlan.WlanGetAvailableNetworkList(_handle, ref _interface, 0, IntPtr.Zero, out var list);
        if (error != 0)
        {
            accessDenied = error == Wlan.ERROR_ACCESS_DENIED;
            return [];
        }
        try
        {
            int count = Marshal.ReadInt32(list);
            int size = Marshal.SizeOf<Wlan.WLAN_AVAILABLE_NETWORK>();
            for (int i = 0; i < count; i++)
            {
                var n = Marshal.PtrToStructure<Wlan.WLAN_AVAILABLE_NETWORK>(list + 8 + i * size);
                string ssid = n.Ssid.ToText();
                if (string.IsNullOrWhiteSpace(ssid)) continue; // hidden network

                bool hasProfile = (n.Flags & Wlan.WLAN_AVAILABLE_NETWORK_HAS_PROFILE) != 0 && !string.IsNullOrEmpty(n.ProfileName);
                bool connected = (n.Flags & Wlan.WLAN_AVAILABLE_NETWORK_CONNECTED) != 0;
                var entry = new WifiNetwork(ssid, hasProfile ? n.ProfileName : null, (int)n.SignalQuality, n.SecurityEnabled != 0, connected);
                if (result.TryGetValue(ssid, out var existing))
                {
                    entry = existing with
                    {
                        ProfileName = existing.ProfileName ?? entry.ProfileName,
                        Signal = Math.Max(existing.Signal, entry.Signal),
                        Connected = existing.Connected || entry.Connected,
                    };
                }
                result[ssid] = entry;
            }
        }
        finally
        {
            Wlan.WlanFreeMemory(list);
        }
        return result.Values
            .OrderByDescending(n => n.Connected)
            .ThenByDescending(n => n.ProfileName != null)
            .ThenByDescending(n => n.Signal)
            .ToList();
    }

    public bool Connect(string profileName)
    {
        if (_handle == IntPtr.Zero || !HasAdapter) return false;
        var parameters = new Wlan.WLAN_CONNECTION_PARAMETERS { ConnectionMode = 0, Profile = profileName, BssType = 1 };
        int error = Wlan.WlanConnect(_handle, ref _interface, ref parameters, IntPtr.Zero);
        if (error != 0) Log.Info($"WlanConnect('{profileName}') failed with {error}");
        return error == 0;
    }

    private void FindInterface()
    {
        HasAdapter = false;
        if (Wlan.WlanEnumInterfaces(_handle, IntPtr.Zero, out var list) != 0) return;
        try
        {
            if (Marshal.ReadInt32(list) > 0)
            {
                var info = Marshal.PtrToStructure<Wlan.WLAN_INTERFACE_INFO>(list + 8);
                _interface = info.InterfaceGuid;
                HasAdapter = true;
            }
        }
        finally
        {
            Wlan.WlanFreeMemory(list);
        }
    }

    // Runs on a WLAN service thread.
    private void OnNotification(ref Wlan.WLAN_NOTIFICATION_DATA data, IntPtr context)
    {
        uint code = data.NotificationCode;
        if (data.NotificationSource == Wlan.WLAN_NOTIFICATION_SOURCE_ACM)
        {
            switch (code)
            {
                case Wlan.AcmScanComplete or Wlan.AcmScanFail:
                    _dispatcher.BeginInvoke(() => ScanCompleted?.Invoke());
                    return;
                case Wlan.AcmInterfaceArrival or Wlan.AcmInterfaceRemoval:
                    _dispatcher.BeginInvoke(() => HasAdapter = false);
                    break;
                case Wlan.AcmConnectionComplete or Wlan.AcmDisconnected:
                    break;
                default:
                    return;
            }
        }
        else if (code == Wlan.MsmSignalQualityChange)
        {
            var now = DateTime.UtcNow;
            if (now - _lastSignalUpdate < SignalThrottle) return;
            _lastSignalUpdate = now;
        }
        else if (code is not (Wlan.MsmConnected or Wlan.MsmDisconnected or Wlan.MsmRadioStateChange))
        {
            return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            _debounce.Stop();
            _debounce.Start();
        });
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        Wlan.WlanRegisterNotification(_handle, 0, true, null, IntPtr.Zero, IntPtr.Zero, out _);
        Wlan.WlanCloseHandle(_handle, IntPtr.Zero);
        _handle = IntPtr.Zero;
    }
}
