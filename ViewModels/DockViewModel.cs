using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using SkylineShell.Interop;
using SkylineShell.Services;

namespace SkylineShell.ViewModels;

public enum DockItemKind
{
    Start,
    App,
    Separator,
    Downloads,
    Trash,
}

/// <summary>One dock tile: the Start button, a pinned or running app, or the separator.</summary>
public sealed class DockItem : ObservableObject
{
    private bool _running, _active, _attention, _dropBefore, _dropTarget;
    private string? _badge;
    private string _name = "";
    private ImageSource? _icon;

    public required DockItemKind Kind { get; init; }
    public required string Key { get; init; }

    internal DockPin? Pin { get; set; }
    internal List<TaskWindow> Windows { get; } = [];

    /// <summary>Launch target of an unpinned running app (exe path or shell:AppsFolder\AUMID).</summary>
    internal string? LaunchPath { get; set; }

    public bool IsPinned => Pin != null;
    public bool IsApp => Kind == DockItemKind.App;
    public bool IsSeparator => Kind == DockItemKind.Separator;
    public bool IsStart => Kind == DockItemKind.Start;
    public bool IsTrash => Kind == DockItemKind.Trash;
    public bool IsDownloads => Kind == DockItemKind.Downloads;

    /// <summary>Everything except separators grows under the pointer.</summary>
    public bool IsMagnifiable => Kind != DockItemKind.Separator;

    /// <summary>Highlighted while something dragged over it would be dropped on it (open with / Recycle Bin).</summary>
    public bool IsDropTarget { get => _dropTarget; set => Set(ref _dropTarget, value); }

    public string Name { get => _name; set => Set(ref _name, value); }
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    public bool IsRunning { get => _running; set => Set(ref _running, value); }
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    public bool IsAttention { get => _attention; set => Set(ref _attention, value); }
    public string? Badge { get => _badge; set => Set(ref _badge, value); }

    /// <summary>Drag and drop insertion marker.</summary>
    public bool DropBefore { get => _dropBefore; set => Set(ref _dropBefore, value); }

    public string ToolTipText => Name;
}

/// <summary>
/// Dock contents: Start, pinned apps (running or not), a separator, then running apps that are not pinned.
/// Pins come from the Windows taskbar on first run and are then managed here.
/// </summary>
public sealed class DockViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Icon bitmap size: 128 px covers 64 px icons magnified 1.4x at 125 %; bigger docks, magnification or DPI get 256 px.
    /// Cached per path and size.
    /// </summary>
    internal static int IconPixels
    {
        get
        {
            var monitors = MonitorHelper.GetMonitors();
            double dpi = monitors.Count > 0 ? monitors.Max(m => m.Scale) : 1;
            double needed = Math.Clamp(App.Settings.Current.DockIconSize, 24, 64) * Math.Clamp(App.Settings.Current.DockMagnificationScale, 1, 1.8) * dpi;
            return needed > 128 ? 256 : 128;
        }
    }

    private int _iconPixels = IconPixels;
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly TaskWindowService _windows;
    private readonly RecycleBinService _recycleBin = new(System.Windows.Threading.Dispatcher.CurrentDispatcher);

    internal DockViewModel(TaskWindowService windows)
    {
        _windows = windows;
        if (!App.Settings.Current.DockPinsImported)
        {
            var pins = AppIdentity.ImportTaskbarPins();
            App.Settings.Update(s =>
            {
                s.DockPins = pins;
                s.DockPinsImported = true;
            });
            Log.Info($"Dock: imported {pins.Count} taskbar pins: {string.Join(", ", pins.Select(p => p.Name))}");
        }
        _windows.Changed += Rebuild;
        _windows.Updated += OnWindowUpdated;
        App.Settings.Changed += OnSettingsChanged;
        _metrics = Metrics;
        _recycleBin.Changed += () =>
        {
            if (Existing("trash") is { } trash) trash.Icon = _recycleBin.Icon;
        };
        _recycleBin.Start();
        Rebuild();
    }

    public ObservableCollection<DockItem> Items { get; } = [];

    // Sizes in DIPs. Everything scales with the icon size (K = 1 at 48 px icons).
    public double IconSize => Math.Clamp(App.Settings.Current.DockIconSize, 24, 64);
    public double K => IconSize / 48.0;
    public double Spacing => Math.Clamp(App.Settings.Current.DockSpacing, 0, 20);
    public double TileWidth => IconSize + Spacing;
    public double IconRowHeight => IconSize;
    public double TopPadding => Math.Round(6 * K);
    public double IndicatorHeight => Math.Max(6, Math.Round(8 * K));
    public double PlateHeight => TopPadding + IconSize + IndicatorHeight;
    public double PlatePadding => Math.Max(3, Math.Round(4 * K));
    public double SeparatorWidth => Math.Max(9, Math.Round(Spacing + 8 * K));
    public double CornerRadius => Math.Min(PlateHeight / 2, Math.Clamp(App.Settings.Current.DockCornerRadius, 0, 40) * K);
    private double _dpiScale = 1;

    /// <summary>Device pixels per DIP on the dock's monitor (set by the dock window), for pixel-exact dots.</summary>
    public double DpiScale
    {
        get => _dpiScale;
        set
        {
            if (!Set(ref _dpiScale, value)) return;
            OnPropertyChanged(nameof(DotSize));
            OnPropertyChanged(nameof(ActiveDotSize));
        }
    }

    /// <summary>Running indicator: a circle of a whole number of device pixels (4 px at 100 %).</summary>
    public double DotSize => Math.Max(3, Math.Round(4 * DpiScale)) / DpiScale;

    /// <summary>The active app's indicator: slightly larger (and fully opaque), still a circle.</summary>
    public double ActiveDotSize => Math.Max(4, Math.Round(5.5 * DpiScale)) / DpiScale;
    public double BadgeSize => Math.Max(13, Math.Round(18 * K));
    public double BadgeFontSize => Math.Max(8.5, Math.Round(11 * K * 2) / 2);
    public double LabelFontSize => Math.Max(11, Math.Round(12 * Math.Sqrt(K) * 2) / 2);
    public Thickness StartMargin => new(Math.Round(9 * K));
    public Thickness SeparatorMargin => new(0, TopPadding + Math.Round(4 * K), 0, Math.Round(IndicatorHeight / 2));

    /// <summary>Icon scale under the pointer (1 = off, up to 1.8).</summary>
    public double MagnifyScale => Math.Clamp(App.Settings.Current.DockMagnificationScale, 1, 1.8);
    public bool Magnification => MagnifyScale > 1.001;

    private string _metrics = "";

    private string Metrics => $"{IconSize}|{Spacing}|{App.Settings.Current.DockCornerRadius}|{MagnifyScale}";

    private void OnSettingsChanged()
    {
        string metrics = Metrics;
        if (metrics != _metrics)
        {
            _metrics = metrics;
            OnPropertyChanged(string.Empty); // every size above derives from the same settings
            int pixels = IconPixels;
            if (pixels != _iconPixels)
            {
                // Bigger dock or magnification: reload the icons at the size they are now shown at.
                _iconPixels = pixels;
                foreach (var item in Items.Where(i => i.IsApp)) item.Icon = null;
            }
            MetricsChanged?.Invoke();
        }
        Rebuild();
    }

    /// <summary>Icon size, spacing, radius or magnification changed: the window re-lays itself out.</summary>
    public event Action? MetricsChanged;

    /// <summary>Raised when an app's attention request ended or it became active (the view stops its bounce).</summary>
    public event Action<DockItem>? AttentionEnded;

    /// <summary>Raised when an app asks for attention (the view bounces its tile).</summary>
    public event Action<DockItem>? AttentionRequested;

    private void Rebuild()
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            RebuildItems();
        }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms > 8) Log.Trace($"Dock: rebuild took {ms:0} ms");
        }
    }

    private void RebuildItems()
    {
        var pins = App.Settings.Current.DockPins;
        var wanted = new List<DockItem> { Existing("start") ?? new DockItem { Kind = DockItemKind.Start, Key = "start", Name = "Start" } };

        // Pass 1: windows whose AUMID matches a pin; pass 2: executable path; the rest are grouped by app.
        var assigned = new Dictionary<TaskWindow, int>();
        var windows = _windows.Windows.ToList();
        for (int i = 0; i < pins.Count; i++)
            foreach (var w in windows.Where(w => !assigned.ContainsKey(w) && pins[i].Aumid != null && w.Aumid != null
                         && pins[i].Aumid!.Equals(w.Aumid, StringComparison.OrdinalIgnoreCase)))
                assigned[w] = i;
        for (int i = 0; i < pins.Count; i++)
            foreach (var w in windows.Where(w => !assigned.ContainsKey(w) && pins[i].ExePath != null && w.ExePath != null
                         && pins[i].ExePath!.Equals(w.ExePath, StringComparison.OrdinalIgnoreCase)
                         && !pins.Any(p => p.Aumid != null && w.Aumid != null && p.Aumid.Equals(w.Aumid, StringComparison.OrdinalIgnoreCase))))
                assigned[w] = i;

        for (int i = 0; i < pins.Count; i++)
        {
            var pin = pins[i];
            string key = "pin:" + pin.Path.ToLowerInvariant();
            var item = Existing(key) ?? new DockItem { Kind = DockItemKind.App, Key = key };
            item.Pin = pin;
            item.Name = pin.Name;
            if (item.Icon is null) RequestIcon(item, pin.Path);
            item.Windows.Clear();
            item.Windows.AddRange(windows.Where(w => assigned.TryGetValue(w, out int p) && p == i));
            wanted.Add(item);
        }

        var running = windows.Where(w => !assigned.ContainsKey(w)).GroupBy(w => w.Key).ToList();
        if (running.Count > 0 && App.Settings.Current.DockSeparateRunning)
            wanted.Add(Existing("separator") ?? new DockItem { Kind = DockItemKind.Separator, Key = "separator" });
        foreach (var group in running)
        {
            string key = "run:" + group.Key;
            var first = group.First();
            var item = Existing(key) ?? new DockItem { Kind = DockItemKind.App, Key = key };
            item.Pin = null;
            if (item.LaunchPath is null || item.Name.Length == 0)
            {
                // Identity, name and icon are resolved once per item; the shell calls run in the background.
                item.LaunchPath = first.Aumid != null && WindowActions.GetPackagedAppId(first.ProcessId) == first.Aumid
                    ? "shell:AppsFolder\\" + first.Aumid
                    : first.ExePath;
                if (item.LaunchPath is { } path && path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    item.Name = first.Title;
                    IconLoader.Load<string>("name|" + path, () => AppIdentity.DisplayName(path), name =>
                    {
                        if (name != null) item.Name = name;
                    });
                }
                else item.Name = item.LaunchPath is { } exe ? ActiveWindowService.FriendlyName(exe) : first.Title;
                if (item.Name.Length == 0) item.Name = first.Title.Length > 0 ? first.Title : "App";
            }
            if (item.Icon is null && item.LaunchPath is { } p) RequestIcon(item, p);
            item.Windows.Clear();
            item.Windows.AddRange(group);
            wanted.Add(item);
        }

        // Right-hand section, like the macOS Dock: | [Downloads] [Recycle Bin]
        wanted.Add(Existing("separator-right") ?? new DockItem { Kind = DockItemKind.Separator, Key = "separator-right" });
        if (App.Settings.Current.DockShowDownloads && DownloadsFolder is { } downloads)
        {
            var item = Existing("downloads") ?? new DockItem { Kind = DockItemKind.Downloads, Key = "downloads", Name = "Downloads" };
            if (item.Icon is null) RequestIcon(item, downloads);
            wanted.Add(item);
        }
        var trash = Existing("trash") ?? new DockItem { Kind = DockItemKind.Trash, Key = "trash", Name = "Recycle Bin" };
        trash.Icon = _recycleBin.Icon;
        wanted.Add(trash);

        Sync(wanted);
        UpdateStates();
    }

    /// <summary>The user's Downloads folder (known folder), or null.</summary>
    internal static string? DownloadsFolder
    {
        get
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) != 0) return null;
            string? result = System.Runtime.InteropServices.Marshal.PtrToStringUni(path);
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);
            return Directory.Exists(result) ? result : null;
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    private DockItem? Existing(string key) => Items.FirstOrDefault(i => i.Key == key);

    private void Sync(List<DockItem> wanted)
    {
        foreach (var stale in Items.Where(i => !wanted.Contains(i)).ToList()) Items.Remove(stale);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = Items.IndexOf(wanted[i]);
            if (at < 0) Items.Insert(i, wanted[i]);
            else if (at != i) Items.Move(at, i);
        }
    }

    private void OnWindowUpdated(TaskWindow? window)
    {
        var item = window is null ? null : Items.FirstOrDefault(i => i.Windows.Contains(window));
        if (window is { Attention: true } && item != null && _activation.LaunchedRecently(item))
        {
            // The app was just started from the dock and Windows refused it the foreground: that flash is ours, not the app's.
            window.Attention = false;
            TaskWindowService.SuppressAttention(window.Hwnd);
            Log.Trace($"Dock: flash of the just-launched {item.Name} ignored");
        }
        bool wasAttention = item?.IsAttention == true;
        UpdateStates();
        // Like macOS: one request bounces the tile (three bounces), then only the orange dot remains. Windows repeats
        // the flash about once a second; those repeats do not bounce again until the attention has ended.
        if (window is { Attention: true } && item != null && !wasAttention && !item.IsActive)
            AttentionRequested?.Invoke(item);
    }

    private void UpdateStates()
    {
        IntPtr active = _windows.ActiveWindow;
        foreach (var item in Items.Where(i => i.IsApp))
        {
            bool wasAttention = item.IsAttention, wasActive = item.IsActive;
            item.IsRunning = item.Windows.Count > 0;
            item.IsActive = item.Windows.Any(w => w.Hwnd == active);
            item.IsAttention = item.Windows.Any(w => w.Attention);
            // The bounce belongs to the attention request: it stops as soon as that ends or the app comes to the front.
            if ((wasAttention && !item.IsAttention) || (!wasActive && item.IsActive)) AttentionEnded?.Invoke(item);
            item.Badge = item.Windows.Select(w => w.Badge).FirstOrDefault(b => b != null);
        }
    }

    /// <summary>Sets the tile's icon now when it is cached, else loads it in the background (the tile is blank meanwhile).</summary>
    private static void RequestIcon(DockItem item, string path)
    {
        int pixels = IconPixels;
        string key = pixels + "|" + path;
        if (IconCache.TryGetValue(key, out var cached))
        {
            item.Icon = cached;
            return;
        }
        string expanded = Environment.ExpandEnvironmentVariables(path);
        IconLoader.Load<ImageSource>(key, () => ShellIcons.Get(expanded, pixels, padFullBleed: true), icon =>
        {
            IconCache[key] = icon;
            item.Icon ??= icon;
        });
    }

    internal static ImageSource? IconFor(string path)
    {
        int pixels = IconPixels;
        string key = pixels + "|" + path;
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        var icon = ShellIcons.Get(Environment.ExpandEnvironmentVariables(path), pixels, padFullBleed: true);
        IconCache[key] = icon;
        return icon;
    }

    // ---------------- actions ----------------

    private readonly DockActivation _activation = new();

    /// <summary>The click state machine (see <see cref="DockActivation"/>).</summary>
    internal DockActivation Activation => _activation;

    /// <summary>The app window that is in front, ignoring Skyline Shell's own panels.</summary>
    internal IntPtr ExternalForeground() => _windows.ExternalForeground();

    /// <summary>
    /// Click on a tile. Start, Recycle Bin and Downloads have fixed actions (null result); app tiles go through the state
    /// machine with the window that was in front when the button went down.
    /// </summary>
    internal DockClickResult? Activate(DockItem item, IntPtr foreground, bool forceNew)
    {
        if (item.IsStart)
        {
            OpenStart();
            return null;
        }
        if (item.IsTrash)
        {
            RecycleBinService.Open();
            return null;
        }
        if (item.IsDownloads) return null; // the view opens the Downloads stack
        return _activation.Click(item, foreground, forceNew, Launch);
    }

    internal static void Focus(TaskWindow window) => DockActivation.Focus(window);

    internal void Launch(DockItem item, bool newWindow)
    {
        string? target = item.Pin?.Path ?? item.LaunchPath;
        if (target is null) return;
        string? arguments = item.Pin?.Arguments;
        if (newWindow)
        {
            // Apps that focus their existing window when started again need an explicit "new window" (shared with quick launch).
            string? exePath = item.Pin?.ExePath ?? item.Windows.FirstOrDefault()?.ExePath ?? item.LaunchPath;
            string exe = Path.GetFileNameWithoutExtension(exePath ?? "");
            string started = exePath != null && exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !exePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
                ? exePath : target;
            var (newTarget, newArguments) = AppMatcher.NewWindow(exe, started, arguments);
            if (newTarget != started || newArguments != arguments) (target, arguments) = (newTarget ?? target, newArguments);
        }
        Log.Trace($"Dock: launching {target} {arguments}");
        SystemActions.Open(target, arguments);
    }

    /// <summary>Opens the Windows Start menu (explorer handles SC_TASKLIST even while its taskbar is hidden).</summary>
    internal static void OpenStart()
    {
        IntPtr tray = IntPtr.Zero;
        uint own = (uint)Environment.ProcessId;
        while ((tray = Tray.FindWindowEx(IntPtr.Zero, tray, "Shell_TrayWnd", null)) != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(tray, out uint pid);
            if (pid != own) break;
        }
        if (tray != IntPtr.Zero)
        {
            NativeMethods.PostMessage(tray, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(0xF130) /* SC_TASKLIST */, IntPtr.Zero);
            return;
        }
        WindowActions.SendChord(0x5B /* VK_LWIN */);
    }

    /// <summary>Files dropped on an app tile open with that app.</summary>
    internal void OpenWith(DockItem item, IReadOnlyList<string> files)
    {
        string? launch = item.Pin?.Path ?? item.LaunchPath;
        string? exe = item.Pin?.ExePath ?? (launch != null && launch.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? launch : null)
            ?? item.Windows.FirstOrDefault()?.ExePath;
        string? aumid = item.Pin?.Aumid ?? item.Windows.FirstOrDefault()?.Aumid
            ?? (launch != null && launch.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ? launch["shell:AppsFolder\\".Length..] : null);
        // Packaged apps run from WindowsApps and must be activated through their AUMID, not started directly.
        if (exe != null && exe.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) && aumid != null) exe = null;
        DockDropData.OpenWith(exe, aumid, files);
    }

    /// <summary>"Add App…": pick an executable, shortcut or link and pin it.</summary>
    internal void AddApp()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add an app to the dock",
            Filter = "Apps and shortcuts (*.exe;*.lnk;*.url;*.appref-ms)|*.exe;*.lnk;*.url;*.appref-ms|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + "\\Programs",
        };
        if (dialog.ShowDialog() == true) PinFiles([dialog.FileName], null);
    }

    internal static void EmptyRecycleBin() => RecycleBinService.Empty(IntPtr.Zero);

    internal void RecycleBinProperties() => _recycleBin.ShowProperties();

    internal bool RecycleBinFull => _recycleBin.IsFull;

    internal void CloseAll(DockItem item)
    {
        foreach (var window in item.Windows.ToList()) WindowActions.Close(window.Hwnd);
    }

    internal void ShowInFolder(DockItem item)
    {
        string? path = item.Pin?.ExePath ?? item.Windows.FirstOrDefault()?.ExePath ?? item.Pin?.Path;
        if (path is null || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Process.Start(new ProcessStartInfo(AppIdentity.ExplorerPath, $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Show in folder failed", ex);
        }
    }

    internal void SetPinned(DockItem item, bool pinned)
    {
        if (pinned == item.IsPinned) return;
        App.Settings.Update(s =>
        {
            if (pinned)
            {
                string? path = item.LaunchPath;
                if (path is null) return;
                var pin = AppIdentity.PinFor(path);
                pin.Name = item.Name;
                pin.Aumid ??= item.Windows.FirstOrDefault()?.Aumid;
                pin.Origin = "SkylineShell";
                s.DockPins.Add(pin);
                s.DockRemovedPins.RemoveAll(p => AppIdentity.SameApp(p, pin));
            }
            else if (item.Pin is { } removed)
            {
                s.DockPins.RemoveAll(p => ReferenceEquals(p, removed));
                // Removed by hand: taskbar sync must never add it back.
                if (!s.DockRemovedPins.Any(p => AppIdentity.SameApp(p, removed))) s.DockRemovedPins.Add(removed);
            }
        });
    }

    /// <summary>Drag and drop: moves (or pins) an app before <paramref name="before"/> (null = end of the pins).</summary>
    internal void MovePin(DockItem item, DockItem? before)
    {
        App.Settings.Update(s =>
        {
            DockPin? pin = item.Pin;
            if (pin is null)
            {
                if (item.LaunchPath is null) return;
                pin = AppIdentity.PinFor(item.LaunchPath);
                pin.Name = item.Name;
                pin.Aumid ??= item.Windows.FirstOrDefault()?.Aumid;
                pin.Origin = "SkylineShell";
                s.DockRemovedPins.RemoveAll(p => AppIdentity.SameApp(p, pin!));
            }
            else s.DockPins.Remove(pin);
            int index = before?.Pin is { } target ? s.DockPins.IndexOf(target) : -1;
            if (index < 0) s.DockPins.Add(pin);
            else s.DockPins.Insert(index, pin);
        });
    }

    /// <summary>Files or shortcuts dropped on the dock become pins.</summary>
    internal void PinFiles(IEnumerable<string> paths, DockItem? before)
    {
        App.Settings.Update(s =>
        {
            int index = before?.Pin is { } target ? s.DockPins.IndexOf(target) : s.DockPins.Count;
            if (index < 0) index = s.DockPins.Count;
            foreach (var path in paths)
            {
                var pin = AppIdentity.PinFor(path);
                pin.Origin = "SkylineShell";
                if (s.DockPins.Any(p => AppIdentity.SameApp(p, pin))) continue; // already in the dock
                s.DockPins.Insert(index++, pin);
                s.DockRemovedPins.RemoveAll(p => AppIdentity.SameApp(p, pin));
            }
        });
    }

    /// <summary>Dock icon size presets (the Preferences slider and Ctrl + mouse wheel set any size from 24 to 64 px).</summary>
    private static void AddIconSizes(List<MenuEntry> entries)
    {
        double current = Math.Clamp(App.Settings.Current.DockIconSize, 24, 64);
        entries.Add(MenuEntry.Caption($"Icon Size ({current:0} px)"));
        foreach (var (name, size) in new[] { ("Small", 32.0), ("Medium", 40.0), ("Large", 52.0), ("Extra Large", 64.0) })
            entries.Add(MenuEntry.Item(name, () => App.Settings.Update(s => s.DockIconSize = size), isChecked: current == size));
        entries.Add(MenuEntry.Caption("Ctrl + scroll over the Dock: any size"));
    }

    internal IReadOnlyList<MenuEntry> MenuFor(DockItem item)
    {
        var entries = new List<MenuEntry>();
        if (item.IsStart || item.IsSeparator)
        {
            if (item.IsStart) entries.Add(MenuEntry.Item("Open Start", OpenStart));
            entries.Add(MenuEntry.Item("Add App…", AddApp));
            entries.Add(MenuEntry.Separator());
            AddIconSizes(entries);
            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Item("Dock Preferences…", () => App.ShowPreferences("Dock")));
            return entries;
        }
        if (item.IsTrash)
        {
            entries.Add(MenuEntry.Item("Open", RecycleBinService.Open));
            entries.Add(MenuEntry.Item("Empty Recycle Bin…", EmptyRecycleBin, enabled: _recycleBin.IsFull));
            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Item("Properties", RecycleBinProperties));
            return entries;
        }
        if (item.IsDownloads)
        {
            entries.Add(MenuEntry.Item("Open Downloads", () => { if (DownloadsFolder is { } d) SystemActions.Open(d); }));
            entries.Add(MenuEntry.Separator());
            AddIconSizes(entries);
            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Item("Dock Preferences…", () => App.ShowPreferences("Dock")));
            return entries;
        }
        if (item.Windows.Count > 0)
        {
            entries.Add(MenuEntry.Caption(item.Windows.Count == 1 ? "Window" : $"{item.Windows.Count} windows"));
            foreach (var window in item.Windows)
            {
                var w = window;
                string title = w.Title.Length > 48 ? w.Title[..47] + "…" : w.Title.Length == 0 ? item.Name : w.Title;
                if (w.OtherDesktop) title += " (other desktop)";
                bool hung = WindowActions.IsHung(w.Hwnd);
                if (hung) title += " (not responding)";
                entries.Add(new MenuEntry
                {
                    Text = title,
                    IsChecked = w.Hwnd == _windows.ActiveWindow,
                    Glyph = w.Elevated ? "" : null, // Shield
                    GlyphToolTip = w.Elevated ? "Runs as administrator" + (WindowActions.IsSelfElevated ? "" : ": Windows may limit what Skyline Shell can do with it") : null,
                    Run = () =>
                    {
                        Focus(w);
                        return Task.CompletedTask;
                    },
                });
            }
            if (item.Windows.FirstOrDefault(w => WindowActions.IsHung(w.Hwnd)) is { } frozen
                && !string.Equals(frozen.ExePath, AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase))
                entries.Add(MenuEntry.Item("Force Quit", () => WindowActions.ForceQuit(frozen.ProcessId)));
            entries.Add(MenuEntry.Separator());
        }
        entries.Add(MenuEntry.Item("New Window", () => Launch(item, newWindow: true)));
        bool canShowFolder = (item.Pin?.ExePath ?? item.Windows.FirstOrDefault()?.ExePath) != null;
        entries.Add(MenuEntry.Item("Show in Folder", () => ShowInFolder(item), enabled: canShowFolder));
        entries.Add(MenuEntry.Separator());
        entries.Add(MenuEntry.Item("Keep in Dock", () => SetPinned(item, !item.IsPinned), isChecked: item.IsPinned,
            enabled: item.IsPinned || item.LaunchPath != null));
        if (item.IsPinned && item.Windows.Count == 0)
            entries.Add(MenuEntry.Item("Remove from Dock", () => SetPinned(item, false)));
        entries.Add(MenuEntry.Item("Add App…", AddApp));
        if (item.Windows.Count > 0)
        {
            entries.Add(MenuEntry.Separator());
            entries.Add(MenuEntry.Item(item.Windows.Count == 1 ? "Close Window" : "Close All Windows", () => CloseAll(item)));
        }
        return entries;
    }

    public void Dispose()
    {
        _windows.Changed -= Rebuild;
        _windows.Updated -= OnWindowUpdated;
        App.Settings.Changed -= OnSettingsChanged;
        _recycleBin.Dispose();
    }
}
