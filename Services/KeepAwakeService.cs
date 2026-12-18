using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace SkylineShell.Services;

/// <summary>
/// Keep Awake (Control Center): no sleep and no display time-out or idle lock while on, through
/// SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) on the UI thread, which lives as long
/// as Skyline Shell. Optional duration; turning it off, the duration ending, quitting or the master switch clear it. Not saved.
/// </summary>
internal static class KeepAwakeService
{
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
    private static DispatcherTimer? _timer;

    public static bool IsOn { get; private set; }

    /// <summary>When it turns itself off; null while on "until turned off".</summary>
    public static DateTime? Until { get; private set; }

    public static event Action? Changed;

    /// <param name="duration">Null: until turned off.</param>
    public static void Start(TimeSpan? duration)
    {
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        IsOn = true;
        Until = duration is { } d ? DateTime.Now + d : null;
        _timer?.Stop();
        if (duration is { } span)
        {
            _timer = new DispatcherTimer { Interval = span };
            _timer.Tick += (_, _) => Stop();
            _timer.Start();
        }
        Log.Info($"Keep Awake on {(Until is { } u ? "until " + u.ToString("HH:mm") : "until turned off")}");
        Changed?.Invoke();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
        if (!IsOn) return;
        SetThreadExecutionState(ES_CONTINUOUS);
        IsOn = false;
        Until = null;
        Log.Info("Keep Awake off");
        Changed?.Invoke();
    }

    public static string Description => !IsOn ? "Off" : Until is { } u ? $"Until {u:HH:mm}" : "On";

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
