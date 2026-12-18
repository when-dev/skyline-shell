using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

public enum PowerMode
{
    Unknown,
    BestEfficiency,
    Balanced,
    BestPerformance,
}

/// <summary>
/// Battery level/charging from GetSystemPowerStatus, refreshed only on WM_POWERBROADCAST
/// (power source, percentage and saver notifications registered on the message window).
/// </summary>
internal sealed class BatteryService : IDisposable
{
    private static readonly Guid BatteryPercentage = new("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");
    private static readonly Guid PowerSource = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
    private static readonly Guid PowerSaving = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");

    // Windows 11 "Power mode" overlay schemes.
    private static readonly Guid OverlayEfficiency = new("961CC777-2547-4F9D-8174-7D86181B8A7A");
    private static readonly Guid OverlayBalanced = Guid.Empty;
    private static readonly Guid OverlayPerformance = new("DED574B5-45A0-4F42-8737-46345C09C238");

    private readonly List<IntPtr> _registrations = [];

    public bool HasBattery { get; private set; }
    public int Percent { get; private set; }
    public bool PluggedIn { get; private set; }
    public bool Charging { get; private set; }
    public bool Saver { get; private set; }

    /// <summary>Seconds of battery left, or -1 when unknown (always unknown while plugged in).</summary>
    public int SecondsRemaining { get; private set; } = -1;

    public event Action? Changed;

    public void Start(IntPtr messageWindow)
    {
        Refresh();
        if (!HasBattery) return;
        foreach (var guid in new[] { BatteryPercentage, PowerSource, PowerSaving })
        {
            var g = guid;
            var handle = RegisterPowerSettingNotification(messageWindow, ref g, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);
            if (handle != IntPtr.Zero) _registrations.Add(handle);
        }
    }

    public void OnPowerBroadcast(int eventType)
    {
        if (eventType is PBT_POWERSETTINGCHANGE or PBT_APMPOWERSTATUSCHANGE or PBT_APMRESUMEAUTOMATIC) Refresh();
    }

    public void Refresh()
    {
        if (!GetSystemPowerStatus(out var status)) return;
        Log.Trace($"Battery refresh: {status.BatteryLifePercent}% flag={status.BatteryFlag}");
        HasBattery = status.BatteryFlag != 255 && (status.BatteryFlag & 128) == 0 && status.BatteryLifePercent != 255;
        Percent = Math.Min(100, (int)status.BatteryLifePercent);
        PluggedIn = status.ACLineStatus == 1;
        Charging = (status.BatteryFlag & 8) != 0;
        Saver = status.SystemStatusFlag == 1;
        SecondsRemaining = PluggedIn ? -1 : status.BatteryLifeTime;
        Changed?.Invoke();
    }

    // Classic power plans. Overlays only apply while the Balanced plan is active.
    private static readonly Guid PlanBalanced = new("381B4222-F694-41F0-9685-FF5BB260DF2E");
    private static readonly Guid PlanPowerSaver = new("A1841308-3541-4FAB-BC81-F71556F20B4A");
    private static readonly Guid PlanHighPerformance = new("8C5E7FDA-E8BF-4A96-9A85-A6E23A8C635C");
    private static readonly Guid PlanUltimate = new("E9A42B02-D5DF-448D-AA00-03F14749EB61");

    public static PowerMode GetPowerMode()
    {
        try
        {
            var plan = GetActivePlan();
            if (plan == PlanHighPerformance || plan == PlanUltimate) return PowerMode.BestPerformance;
            if (plan == PlanPowerSaver) return PowerMode.BestEfficiency;
            if (PowerGetEffectiveOverlayScheme(out var scheme) != 0) return PowerMode.Unknown;
            if (scheme == OverlayEfficiency) return PowerMode.BestEfficiency;
            if (scheme == OverlayPerformance) return PowerMode.BestPerformance;
            return scheme == OverlayBalanced ? PowerMode.Balanced : PowerMode.Unknown;
        }
        catch (EntryPointNotFoundException)
        {
            return PowerMode.Unknown;
        }
    }

    /// <summary>Sets the Windows 11 power mode, switching to the Balanced plan first if a classic plan is active.</summary>
    public static bool SetPowerMode(PowerMode mode)
    {
        var scheme = mode switch
        {
            PowerMode.BestEfficiency => OverlayEfficiency,
            PowerMode.BestPerformance => OverlayPerformance,
            _ => OverlayBalanced,
        };
        try
        {
            if (GetActivePlan() is Guid plan && plan != PlanBalanced)
            {
                var balanced = PlanBalanced;
                uint planError = PowerSetActiveScheme(IntPtr.Zero, ref balanced);
                if (planError != 0) Log.Info($"PowerSetActiveScheme(Balanced) failed with {planError}");
            }
            uint error = PowerSetActiveOverlayScheme(scheme);
            if (error != 0) Log.Info($"PowerSetActiveOverlayScheme failed with {error}");
            return error == 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static Guid? GetActivePlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
        try
        {
            return System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public void Dispose()
    {
        foreach (var handle in _registrations) UnregisterPowerSettingNotification(handle);
        _registrations.Clear();
    }
}
