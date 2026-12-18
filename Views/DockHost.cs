using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.ViewModels;

namespace SkylineShell.Views;

/// <summary>Owns the dock (window tracker, view model, window) while "Use Skyline Shell dock" is on. Dock on the primary monitor.</summary>
internal sealed class DockHost : IDisposable
{
    private readonly TaskWindowService _windows;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private TaskbarPinSync? _pinSync;
    private DockViewModel? _viewModel;
    private DockWindow? _window;

    public DockHost(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _windows = new TaskWindowService(dispatcher);
    }

    public bool IsRunning => _window != null;

    internal DockWindow? Window => _window;
    internal DockViewModel? ViewModel => _viewModel;

    public void Start()
    {
        if (_window != null) return;
        _windows.Start();
        _viewModel = new DockViewModel(_windows);
        _window = new DockWindow(_viewModel, PrimaryMonitor());
        _window.Show();
        _pinSync = new TaskbarPinSync(_dispatcher);
        _pinSync.AnimateRemoval = (pins, apply) =>
        {
            if (_window is { } window) window.PoofPins(pins, apply);
            else apply();
        };
        _pinSync.Start();
        if (Log.TraceEnabled) StartStallWatch();
        MemoryTrimmer.Schedule(4000);
        Log.Info($"Dock started ({App.Settings.Current.DockMode}, {_viewModel.Items.Count(i => i.IsPinned)} pins, {_windows.Windows.Count} windows)");
    }

    public void Stop()
    {
        if (_window is null) return;
        _pinSync?.Dispose();
        _pinSync = null;
        _stallWatch?.Stop();
        _stallWatch = null;
        _window.CloseDock();
        _window = null;
        _viewModel?.Dispose();
        _viewModel = null;
        _windows.Stop();
        Log.Info("Dock stopped");
        MemoryTrimmer.Schedule();
    }

    private DispatcherTimer? _stallWatch;

    /// <summary>Debug log only: reports when the UI thread was blocked for more than 100 ms (a 50 ms heartbeat came late).</summary>
    private void StartStallWatch()
    {
        long last = System.Diagnostics.Stopwatch.GetTimestamp();
        _stallWatch = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _stallWatch.Tick += (_, _) =>
        {
            double late = System.Diagnostics.Stopwatch.GetElapsedTime(last).TotalMilliseconds - 50;
            last = System.Diagnostics.Stopwatch.GetTimestamp();
            if (late > 100) Log.Trace($"UI thread stalled {late:0} ms");
        };
        _stallWatch.Start();
    }

    public void OnTaskbarCreated() => _window?.OnTaskbarCreated();

    /// <summary>Display, DPI or resume: follow the primary monitor and renegotiate the reservation.</summary>
    public void OnDisplayChanged()
    {
        if (_window is null) return;
        _window.Monitor = PrimaryMonitor();
    }

    private static MonitorInfo PrimaryMonitor()
    {
        var monitors = MonitorHelper.GetMonitors();
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public void Dispose() => Stop();
}
