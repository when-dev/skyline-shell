using System.Collections.ObjectModel;
using System.Windows.Threading;
using SkylineShell.Services;

namespace SkylineShell.ViewModels;

public static class TrayModes
{
    public const string Show = "Show";
    public const string Overflow = "Overflow";
    public const string Hidden = "Hidden";

    /// <summary>New-icon default that follows Windows' own "show on taskbar" choice.</summary>
    public const string LikeWindows = "Windows";
}

/// <summary>
/// Splits the hosted tray icons into the bar and the overflow chevron, using the persisted
/// <see cref="TrayItemSetting"/> list (mode + order, keyed by exe path and icon id).
/// </summary>
public sealed class TrayViewModel : ObservableObject, IDisposable
{
    private readonly TrayHostService _host = App.TrayHost;
    private readonly DispatcherTimer _saveDebounce;
    private bool _hasOverflow;
    private bool _pendingSave;

    internal TrayViewModel()
    {
        _saveDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            if (!_pendingSave) return;
            _pendingSave = false;
            App.Settings.Save();
        };
        _host.Changed += Rebuild;
        App.Settings.Changed += Rebuild;
        Rebuild();
    }

    public ObservableCollection<TrayIcon> Visible { get; } = [];
    public ObservableCollection<TrayIcon> Overflow { get; } = [];

    public bool HasOverflow
    {
        get => _hasOverflow;
        private set => Set(ref _hasOverflow, value);
    }

    /// <summary>Drag and drop: insertion marker after the last item of the bar / overflow list.</summary>
    private bool _dropAtEndVisible, _dropAtEndOverflow, _chevronDropTarget;
    public bool DropAtEndVisible { get => _dropAtEndVisible; set => Set(ref _dropAtEndVisible, value); }
    public bool DropAtEndOverflow { get => _dropAtEndOverflow; set => Set(ref _dropAtEndOverflow, value); }
    public bool ChevronDropTarget { get => _chevronDropTarget; set => Set(ref _chevronDropTarget, value); }

    private static readonly DateTime StartedAt = DateTime.UtcNow;

    private static List<TrayItemSetting> Items => App.Settings.Current.TrayItems;

    public static TrayItemSetting? SettingFor(TrayIcon icon) => Items.FirstOrDefault(i => i.Key == icon.SettingsKey);

    public static string ModeOf(TrayIcon icon) => SettingFor(icon)?.Mode ?? TrayModes.Overflow;

    private void Rebuild()
    {
        var icons = _host.Icons.Where(i => !i.Hidden).ToList();
        foreach (var icon in icons)
        {
            Register(icon);
            Remember(icon);
        }

        int OrderOf(TrayIcon icon) => SettingFor(icon)?.Order ?? int.MaxValue;
        var ordered = icons.OrderBy(OrderOf).ToList();
        Sync(Visible, ordered.Where(i => ModeOf(i) == TrayModes.Show).ToList());
        Sync(Overflow, ordered.Where(i => ModeOf(i) == TrayModes.Overflow).ToList());
        HasOverflow = Overflow.Count > 0;
    }

    /// <summary>First sighting of an icon: remember it with the configured default mode, at the end.</summary>
    private void Register(TrayIcon icon)
    {
        var existing = SettingFor(icon);
        if (existing != null)
        {
            if (existing.ExePath.Length == 0 && icon.ExePath.Length > 0) existing.ExePath = icon.ExePath;
            return;
        }
        // Right after upgrading from a version without per-icon records, keep today's layout (Windows' choice)
        // instead of moving every existing icon into the overflow.
        bool seeding = App.Settings.MigratedFrom is < 3 && DateTime.UtcNow - StartedAt < TimeSpan.FromSeconds(20);
        string mode = seeding ? TrayModes.LikeWindows : App.Settings.Current.TrayNewIconMode;
        mode = mode switch
        {
            TrayModes.Show => TrayModes.Show,
            TrayModes.LikeWindows => App.TrayHost.IsPromotedByWindows(icon.ExeName) ? TrayModes.Show : TrayModes.Overflow,
            _ => TrayModes.Overflow,
        };
        Items.Add(new TrayItemSetting
        {
            Key = icon.SettingsKey,
            ExePath = icon.ExePath,
            Name = icon.ExePath.Length > 0 ? ActiveWindowService.FriendlyName(icon.ExePath) : icon.DisplayName,
            Mode = mode,
            Order = Items.Count == 0 ? 0 : Items.Max(i => i.Order) + 1,
        });
        Log.Trace($"Tray: new icon {icon.SettingsKey} -> {mode}");
        _pendingSave = true;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    public static void SetMode(TrayIcon icon, string mode) =>
        App.Settings.Update(_ =>
        {
            if (SettingFor(icon) is { } item) item.Mode = mode;
        });

    /// <summary>Drag and drop: give the icon a mode and put it before <paramref name="before"/> (or at the end of that group).</summary>
    public static void Place(TrayIcon icon, string mode, TrayIcon? before) =>
        App.Settings.Update(_ =>
        {
            if (SettingFor(icon) is not { } moving) return;
            moving.Mode = mode;
            var order = Items.OrderBy(i => i.Order).Where(i => i != moving).ToList();
            int index;
            if (before != null && SettingFor(before) is { } target && target != moving)
                index = order.IndexOf(target);
            else
            {
                // End of the group: right after its last member.
                int last = order.FindLastIndex(i => i.Mode == mode);
                index = last < 0 ? order.Count : last + 1;
            }
            order.Insert(Math.Clamp(index, 0, order.Count), moving);
            for (int i = 0; i < order.Count; i++) order[i].Order = i;
        });

    /// <summary>Forget the icon's custom mode and position (it gets the default again, at the end).</summary>
    private static readonly HashSet<string> SavedIcons = [];

    /// <summary>Keeps the last tooltip and a cached copy of the icon, so the Tray page can show the app while it is not running.</summary>
    private void Remember(TrayIcon icon)
    {
        if (SettingFor(icon) is not { } setting) return;
        if (!string.IsNullOrWhiteSpace(icon.Tip) && setting.LastTooltip != icon.Tip)
        {
            setting.LastTooltip = icon.Tip;
            ScheduleSave();
        }
        if (icon.Icon is not System.Windows.Media.Imaging.BitmapSource bitmap || !SavedIcons.Add(icon.SettingsKey)) return;
        try
        {
            string folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkylineShell", "TrayIcons");
            System.IO.Directory.CreateDirectory(folder);
            string name = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(icon.SettingsKey)))[..16] + ".png";
            string path = System.IO.Path.Combine(folder, name);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = System.IO.File.Create(path)) encoder.Save(file);
            if (setting.IconFile != path)
            {
                setting.IconFile = path;
                ScheduleSave();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Tray: caching an icon failed", ex);
        }
    }

    private void ScheduleSave()
    {
        _pendingSave = true;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    /// <summary>
    /// "Reset all": the order, every icon's mode and the "New icons" default go back to the defaults (Overflow, in the order
    /// the icons are registered now, then the others by name). The list of known apps is kept.
    /// </summary>
    public static void ResetLayout()
    {
        var live = App.TrayHost.Icons.Select(i => i.SettingsKey).ToList();
        App.Settings.Update(s =>
        {
            s.TrayNewIconMode = TrayModes.Overflow;
            var ordered = s.TrayItems.OrderBy(i => live.IndexOf(i.Key) is var at && at >= 0 ? at : int.MaxValue).ThenBy(i => i.Name).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].Mode = TrayModes.Overflow;
                ordered[i].Order = i;
            }
        });
        Log.Info("Tray: layout reset (order, modes, new-icon default); known apps kept");
    }

    public static void Reset(TrayIcon icon) =>
        App.Settings.Update(s => s.TrayItems.RemoveAll(i => i.Key == icon.SettingsKey));

    /// <summary>Updates in place so existing icon elements (and their tooltips) survive.</summary>
    private static void Sync(ObservableCollection<TrayIcon> target, List<TrayIcon> wanted)
    {
        foreach (var stale in target.Where(i => !wanted.Contains(i)).ToList()) target.Remove(stale);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = target.IndexOf(wanted[i]);
            if (at < 0) target.Insert(i, wanted[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    public void ClearDropMarkers()
    {
        foreach (var icon in _host.Icons) icon.DropBefore = false;
        DropAtEndVisible = DropAtEndOverflow = ChevronDropTarget = false;
    }

    public void Dispose()
    {
        _host.Changed -= Rebuild;
        App.Settings.Changed -= Rebuild;
        if (_pendingSave) App.Settings.Save();
    }
}
