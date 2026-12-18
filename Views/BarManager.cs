using SkylineShell.Services;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.ViewModels;

namespace SkylineShell.Views;

/// <summary>Creates one bar per target monitor and keeps them in sync with display changes.</summary>
internal sealed class BarManager
{
    private readonly BarViewModel _viewModel;
    private readonly List<BarWindow> _bars = [];
    private readonly DispatcherTimer _refreshTimer;

    public BarManager(BarViewModel viewModel)
    {
        _viewModel = viewModel;
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            Refresh();
        };
    }

    /// <summary>Coalesces bursts of WM_DISPLAYCHANGE / DPI notifications.</summary>
    public void ScheduleRefresh()
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    public void Refresh()
    {
        var monitors = MonitorHelper.GetMonitors();
        var wanted = App.Settings.Current.ShowOnAllMonitors ? monitors : monitors.Where(m => m.IsPrimary).ToList();
        if (wanted.Count == 0) wanted = monitors.Take(1).ToList();
        if (!Modules.MenuBar) wanted = []; // menu bar module (or Skyline Shell) switched off: every bar closes, the work area is released

        foreach (var bar in _bars.ToList())
        {
            var monitor = wanted.FirstOrDefault(m => m.DeviceName == bar.Monitor.DeviceName);
            if (monitor is null)
            {
                bar.CloseBar();
                _bars.Remove(bar);
                continue;
            }
            bar.Monitor = monitor;
            bar.Renew();
        }

        foreach (var monitor in wanted.Where(m => _bars.All(b => b.Monitor.DeviceName != m.DeviceName)))
        {
            var bar = new BarWindow(_viewModel, monitor);
            _bars.Add(bar);
            bar.Show();
        }
        ScheduleVerify();
    }

    /// <summary>Bottom edge (physical px) of the bar on the monitor with this device name; null when none or full screen.</summary>
    public int? BarBottomFor(string deviceName) =>
        _bars.FirstOrDefault(b => b.Monitor.DeviceName == deviceName)?.GuardedBottom;

    /// <summary>Checks right away (and repairs) every bar whose work area reservation is missing.</summary>
    public void VerifyNow()
    {
        _verifyTimer ??= CreateVerifyTimer();
        _verifyTimer.Stop();
        _verifyTimer.Interval = TimeSpan.FromMilliseconds(50);
        _verifyTimer.Start();
    }

    public void OnTaskbarCreated()
    {
        foreach (var bar in _bars) bar.OnTaskbarCreated();
        // A freshly started explorer can drop registrations while it initialises; check again shortly.
        _verifyTimer ??= CreateVerifyTimer();
        _verifyTimer.Stop();
        _verifyTimer.Interval = TimeSpan.FromSeconds(3);
        _verifyTimer.Start();
    }

    /// <summary>Work area changed (SPI_SETWORKAREA): re-register any bar whose reservation is gone.</summary>
    public void ScheduleVerify()
    {
        _verifyTimer ??= CreateVerifyTimer();
        if (_verifyTimer.IsEnabled) return;
        _verifyTimer.Interval = TimeSpan.FromMilliseconds(400);
        _verifyTimer.Start();
    }

    /// <summary>Raised after every verification pass (the window guard sweeps then).</summary>
    public event Action? Verified;

    private DispatcherTimer? _verifyTimer;
    private DateTime _repairWindow = DateTime.UtcNow;
    private int _repairs;

    private DispatcherTimer CreateVerifyTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var bar in _bars)
            {
                var monitor = MonitorHelper.GetMonitors().FirstOrDefault(m => m.DeviceName == bar.Monitor.DeviceName);
                if (monitor is null) continue;
                int barBottom = monitor.Bounds.Top + (int)Math.Round(32 * monitor.Scale);
                if (monitor.WorkArea.Top >= barBottom || bar.FullScreenActive) continue;
                if (DateTime.UtcNow - _repairWindow > TimeSpan.FromMinutes(1))
                {
                    _repairWindow = DateTime.UtcNow;
                    _repairs = 0;
                }
                if (++_repairs > 3) continue; // explorer keeps refusing (e.g. full-screen); do not fight it
                Services.Log.Info($"Work area on {monitor.DeviceName} lost the bar reservation; re-registering");
                bar.Monitor = monitor;
                bar.OnTaskbarCreated();
            }
            Verified?.Invoke();
        };
        return timer;
    }

    /// <summary>The bar on the primary monitor (Win+A / Win+N open their panels under it), or null.</summary>
    internal BarWindow? PrimaryBar => _bars.FirstOrDefault(b => b.Monitor.IsPrimary) ?? _bars.FirstOrDefault();

    public void ToggleControlCenter() => PrimaryBar?.ToggleControlCenter();

    public void ToggleClock() => PrimaryBar?.ToggleClock();

    public void CloseAll()
    {
        foreach (var bar in _bars) bar.CloseBar();
        _bars.Clear();
    }
}
