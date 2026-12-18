using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace SkylineShell.Services;

/// <summary>
/// Keeps the dock's pins in step with the Windows taskbar pins ("Pin to taskbar" from Start, etc.). Event driven:
/// a FileSystemWatcher on "User Pinned\TaskBar" (desktop apps) and RegNotifyChangeKeyValue on the Taskband key (whose
/// Favorites value also holds Store/UWP pins and the order). A burst of changes is compared once, 700 ms later.
/// <list type="bullet">
/// <item>Add: pins that were not on the taskbar at the last sync are appended to the dock's pins.</item>
/// <item>Two-way (default): additionally, pins that came from Windows are removed when they are unpinned there; pins added
/// in Skyline Shell never are.</item>
/// <item>Never duplicates an app (same AUMID or executable); an app removed from the dock by hand comes back only when
/// it is pinned again in Windows.</item>
/// </list>
/// </summary>
internal sealed class TaskbarPinSync : IDisposable
{
    private const string TaskbandKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private readonly ManualResetEvent _stop = new(false);
    private FileSystemWatcher? _watcher;
    private Thread? _registryThread;

    public TaskbarPinSync(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Sync();
        };
    }

    /// <summary>Raised after a sync that changed the dock (added, removed).</summary>
    public event Action<int, int>? Synced;

    public void Start()
    {
        string folder = AppIdentity.TaskbarPinFolder;
        if (Directory.Exists(folder))
        {
            _watcher = new FileSystemWatcher(folder, "*.lnk")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            };
            _watcher.Created += (_, _) => Schedule();
            _watcher.Deleted += (_, _) => Schedule();
            _watcher.Renamed += (_, _) => Schedule();
            _watcher.Changed += (_, _) => Schedule();
            _watcher.EnableRaisingEvents = true;
        }
        _registryThread = new Thread(WatchRegistry) { IsBackground = true, Name = "Skyline Shell taskband watch" };
        _registryThread.Start();
        Schedule(); // pins changed while Skyline Shell was not running
    }

    private void Schedule() => _dispatcher.BeginInvoke(() =>
    {
        _debounce.Stop();
        _debounce.Start();
    });

    /// <summary>Waits on RegNotifyChangeKeyValue for the Taskband key (no polling); re-arms after each change.</summary>
    private void WatchRegistry()
    {
        if (RegOpenKeyEx(new IntPtr(unchecked((int)0x80000001)) /* HKCU */, TaskbandKey, 0, 0x0010 /* KEY_NOTIFY */, out var key) != 0)
        {
            Log.Info("Taskbar pin sync: cannot watch the Taskband key");
            return;
        }
        using (key)
        using (var changed = new AutoResetEvent(false))
        {
            while (true)
            {
                if (RegNotifyChangeKeyValue(key, false, 0x00000004 /* REG_NOTIFY_CHANGE_LAST_SET */, changed.SafeWaitHandle, true) != 0) return;
                if (WaitHandle.WaitAny([_stop, changed]) == 0) return;
                Log.Trace("Taskbar pin sync: Taskband changed");
                Schedule();
            }
        }
    }

    /// <summary>
    /// The dock plays its "poof" for pins about to be removed, then calls the action that removes them. Null: remove
    /// at once.
    /// </summary>
    public Action<List<DockPin>, Action>? AnimateRemoval { get; set; }

    /// <summary>
    /// Compares the taskbar pins with the last sync and updates the dock's pins according to the mode.
    /// <list type="bullet">
    /// <item>A pin that was not on the taskbar at the last sync is new: it is added (unless the app is already in the
    /// dock), even if it was removed from the dock by hand earlier: pinning it again in Windows is an explicit choice.</item>
    /// <item>A pin removed from the dock by hand while it stays pinned in Windows is not new, so it is not added back.</item>
    /// <item>Two-way: a dock pin that came from Windows is removed when it disappears from the taskbar pins; pins added in
    /// Skyline Shell are never removed automatically.</item>
    /// </list>
    /// </summary>
    public void Sync()
    {
        List<DockPin> current;
        try
        {
            current = AppIdentity.ImportTaskbarPins();
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar pin sync: reading the pins failed", ex);
            return;
        }
        var settings = App.Settings.Current;
        string mode = settings.DockTaskbarSync;
        var seen = settings.DockTaskbarSeen;

        // Pins from before origins existed: an app that is on the taskbar came from Windows, anything else from Skyline Shell.
        if (settings.DockPins.Any(p => p.Origin is null))
        {
            App.Settings.Update(s =>
            {
                foreach (var pin in s.DockPins.Where(p => p.Origin is null))
                    pin.Origin = current.Any(c => AppIdentity.SameApp(c, pin)) ? "Windows" : "SkylineShell";
            });
            Log.Info("Taskbar pin sync: origins assigned to existing pins");
        }

        if (seen is null)
        {
            // First sync: today's taskbar is the baseline (the dock was imported from it at first run).
            App.Settings.Update(s => s.DockTaskbarSeen = current);
            Log.Info($"Taskbar pin sync: baseline of {current.Count} pins");
            return;
        }

        var toAdd = new List<DockPin>();
        var toRemove = new List<DockPin>();
        if (mode is "Add" or "TwoWay")
        {
            foreach (var pin in current)
            {
                if (seen.Any(p => AppIdentity.SameApp(p, pin))) continue;                     // not new
                if (settings.DockPins.Any(p => AppIdentity.SameApp(p, pin))) continue;        // already in the dock
                toAdd.Add(pin);
            }
        }
        if (mode == "TwoWay")
        {
            foreach (var gone in seen.Where(p => !current.Any(c => AppIdentity.SameApp(c, p))))
                toRemove.AddRange(settings.DockPins.Where(p => p.Origin == "Windows" && AppIdentity.SameApp(p, gone) && !toRemove.Contains(p)));
        }

        void Apply()
        {
            App.Settings.Update(s =>
            {
                foreach (var pin in toAdd)
                {
                    // A new Windows pin is explicit: it also lifts an earlier "removed from the dock by hand".
                    s.DockRemovedPins.RemoveAll(p => AppIdentity.SameApp(p, pin));
                    s.DockPins.Add(pin);
                    Log.Info($"Taskbar pin sync: added {pin.Name} ({pin.Aumid ?? pin.ExePath ?? pin.Path})");
                }
                foreach (var pin in toRemove)
                {
                    s.DockPins.RemoveAll(p => ReferenceEquals(p, pin) || (p.Origin == "Windows" && AppIdentity.SameApp(p, pin)));
                    Log.Info($"Taskbar pin sync: removed {pin.Name} (unpinned in Windows)");
                }
                s.DockTaskbarSeen = current;
            });
            if (toAdd.Count + toRemove.Count > 0) Synced?.Invoke(toAdd.Count, toRemove.Count);
        }

        if (toRemove.Count > 0 && AnimateRemoval is { } animate) animate(toRemove, Apply);
        else Apply();
    }

    /// <summary>"Import now": adds every taskbar pin that is not in the dock (also ones removed by hand earlier).</summary>
    public static int ImportNow()
    {
        var current = AppIdentity.ImportTaskbarPins();
        int added = 0;
        App.Settings.Update(s =>
        {
            foreach (var pin in current)
            {
                s.DockRemovedPins.RemoveAll(p => AppIdentity.SameApp(p, pin));
                if (s.DockPins.Any(p => AppIdentity.SameApp(p, pin))) continue;
                s.DockPins.Add(pin);
                added++;
            }
            s.DockTaskbarSeen = current;
        });
        Log.Info($"Taskbar pins imported: {added} added");
        return added;
    }

    public void Dispose()
    {
        _stop.Set();
        _watcher?.Dispose();
        _watcher = null;
        _debounce.Stop();
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyEx(IntPtr root, string subKey, int options, int access, out SafeRegistryHandle key);

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, int filter, SafeWaitHandle evt, bool asynchronous);
}
