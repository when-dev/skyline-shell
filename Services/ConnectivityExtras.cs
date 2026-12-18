using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace SkylineShell.Services;

/// <summary>
/// Airplane mode through the system radio manager that the Windows Settings page uses (IRadioManager,
/// CLSID 581333F6-…; present on every Windows 10/11 with radios). Airplane mode on = the system radio state off.
/// The tile is hidden when the interface is missing.
/// </summary>
internal static class AirplaneMode
{
    [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadioManager
    {
        [PreserveSig] int IsRMSupported(out uint supported);
        [PreserveSig] int GetUIRadioInstances([MarshalAs(UnmanagedType.IUnknown)] out object instances);
        [PreserveSig] int GetSystemRadioState(out int enabled, out int policyEnabled, out int changeReason);
        [PreserveSig] int SetSystemRadioState(int enabled);
        [PreserveSig] int Refresh();
        [PreserveSig] int OnHardwareSliderChange(int state, int reason);
    }

    private static IRadioManager? _manager;
    private static bool _probed;

    private static IRadioManager? Manager
    {
        get
        {
            if (_probed) return _manager;
            _probed = true;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6"));
                _manager = type is null ? null : Activator.CreateInstance(type) as IRadioManager;
                if (_manager != null && _manager.GetSystemRadioState(out _, out _, out _) != 0) _manager = null;
            }
            catch (Exception ex)
            {
                Log.Info($"Airplane mode unavailable: {ex.Message}");
                _manager = null;
            }
            return _manager;
        }
    }

    public static bool Supported => Manager != null;

    /// <summary>True when airplane mode is on; null when unknown.</summary>
    public static bool? IsOn
    {
        get
        {
            try
            {
                return Manager is { } m && m.GetSystemRadioState(out int enabled, out _, out _) == 0 ? enabled == 0 : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public static bool Set(bool on)
    {
        try
        {
            bool ok = Manager is { } m && m.SetSystemRadioState(on ? 0 : 1) == 0;
            Log.Info($"Airplane mode {(on ? "on" : "off")}: {(ok ? "done" : "failed")}");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Switching airplane mode failed", ex);
            return false;
        }
    }
}

/// <summary>Mobile hotspot (WinRT tethering on the current internet connection). Hidden when not supported.</summary>
internal static class MobileHotspot
{
    private static NetworkOperatorTetheringManager? Manager()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null) return null;
            return NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile) == TetheringCapability.Enabled
                ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile)
                : null;
        }
        catch (Exception ex)
        {
            Log.Info($"Mobile hotspot unavailable: {ex.Message}");
            return null;
        }
    }

    public static bool Supported => Manager() != null;

    public static bool IsOn => Manager()?.TetheringOperationalState == TetheringOperationalState.On;

    public static async Task<bool> SetAsync(bool on)
    {
        if (Manager() is not { } manager) return false;
        try
        {
            var result = on ? await manager.StartTetheringAsync() : await manager.StopTetheringAsync();
            Log.Info($"Mobile hotspot {(on ? "on" : "off")}: {result.Status} {result.AdditionalErrorMessage}");
            return result.Status == TetheringOperationStatus.Success;
        }
        catch (Exception ex)
        {
            Log.Error("Switching the mobile hotspot failed", ex);
            return false;
        }
    }
}
