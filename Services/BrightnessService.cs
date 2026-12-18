using System.Management;
using System.Windows.Threading;

namespace SkylineShell.Services;

/// <summary>
/// Built-in display brightness through WMI (WmiMonitorBrightness / WmiMonitorBrightnessMethods).
/// WMI calls are slow (tens of ms) so they run on the thread pool; slider updates are coalesced
/// so only the latest value is written.
/// </summary>
internal sealed class BrightnessService(Dispatcher dispatcher)
{
    private const string Scope = @"root\WMI";
    private readonly object _gate = new();
    private int? _pending;
    private bool _writing;

    /// <summary>null until detection finishes.</summary>
    public bool? Supported { get; private set; }

    public event Action? SupportChanged;

    /// <summary>Detects support once, off the UI thread.</summary>
    public void DetectAsync() => Task.Run(() =>
    {
        bool supported = Get() != null;
        dispatcher.BeginInvoke(() =>
        {
            Supported = supported;
            SupportChanged?.Invoke();
        });
    });

    public Task<int?> GetAsync() => Task.Run(Get);

    public void Set(int percent)
    {
        lock (_gate)
        {
            _pending = Math.Clamp(percent, 0, 100);
            if (_writing) return;
            _writing = true;
        }
        Task.Run(WriteLoop);
    }

    private void WriteLoop()
    {
        while (true)
        {
            int value;
            lock (_gate)
            {
                if (_pending is not int next)
                {
                    _writing = false;
                    return;
                }
                value = next;
                _pending = null;
            }
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
                using var results = searcher.Get();
                foreach (ManagementObject monitor in results)
                {
                    using (monitor) monitor.InvokeMethod("WmiSetBrightness", [(uint)1, (byte)value]);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Setting brightness failed", ex);
            }
        }
    }

    private static int? Get()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
            using var results = searcher.Get();
            foreach (ManagementObject monitor in results)
            {
                using (monitor) return Convert.ToInt32(monitor["CurrentBrightness"]);
            }
        }
        catch (ManagementException)
        {
            // WMI class not present: external monitor / desktop PC.
        }
        catch (Exception ex)
        {
            Log.Error("Reading brightness failed", ex);
        }
        return null;
    }
}
