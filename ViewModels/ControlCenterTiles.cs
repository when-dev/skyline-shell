using System.Collections.ObjectModel;
using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

/// <summary>Every Control Center tile: id (saved in settings), name, kind, and whether this PC supports it.</summary>
public static class ControlCenterTileCatalog
{
    public sealed record Info(string Id, string Name, string Glyph, string Kind, Func<bool> Supported);

    /// <summary>Default order. Kind: "radio" (Wi-Fi / Bluetooth, one 2×2 tile), "small" (1×1) or "wide" (full width, below).</summary>
    public static readonly IReadOnlyList<Info> All =
    [
        new("wifi", "Wi-Fi", "", "radio", () => App.Wifi.HasAdapter),
        new("bluetooth", "Bluetooth", "", "radio", () => true), // the radio is looked up when the panel opens
        new("nightlight", "Night Light", "\uE706", "small", () => NightLightService.IsOn() is not null),
        new("darkmode", "Dark Mode", "", "small", () => true),
        new("keepawake", "Keep Awake", "", "small", () => true),
        new("screenshot", "Screenshot", "", "small", () => true),
        new("dnd", "Do Not Disturb", "", "small", () => true),
        new("airplane", "Airplane Mode", "", "small", () => AirplaneMode.Supported),
        new("hotspot", "Mobile Hotspot", "", "small", () => MobileHotspot.Supported),
        new("clipboard", "Clipboard", "", "small", () => true),
        new("display", "Display", "", "wide", () => App.Brightness.Supported == true),
        new("sound", "Sound", "", "wide", () => true),
        new("nowplaying", "Now Playing", "", "wide", () => true),
    ];

    public static List<string> Defaults => All.Select(t => t.Id).ToList();

    /// <summary>The tiles to show, in order: the saved list (or the defaults), unknown ids dropped.</summary>
    public static List<string> Shown => (App.Settings.Current.ControlCenterTiles ?? Defaults).Where(id => All.Any(t => t.Id == id)).ToList();
}

/// <summary>A small (1×1) Control Center tile: a round button or toggle, a title and a subtitle; the label may open a page.</summary>
public sealed class SmallTile : ObservableObject
{
    private bool _on;
    private string _subtitle = "";

    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Glyph { get; init; }

    /// <summary>Toggle tiles show On/Off and a filled circle; action tiles run <see cref="Action"/>.</summary>
    public bool IsToggle { get; init; }

    public bool IsOn { get => _on; set => SetOn(value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }

    /// <summary>Toggle: called with the wanted state, returns the state actually reached.</summary>
    public Func<bool, bool>? Toggle { get; init; }

    public ICommand? Action { get; init; }

    /// <summary>The label opens a detail page (Keep Awake durations, Screenshot options, Clipboard list).</summary>
    public ICommand? Detail { get; init; }
    public bool HasDetail => Detail != null;

    public ICommand CircleCommand => Action ?? new RelayCommand(() => IsOn = !IsOn);

    private void SetOn(bool value)
    {
        if (Toggle != null && value != _on) value = Toggle(value);
        Set(ref _on, value, nameof(IsOn));
    }

    /// <summary>Updates the state from outside (no toggle call).</summary>
    public void Reflect(bool on, string subtitle)
    {
        Set(ref _on, on, nameof(IsOn));
        Subtitle = subtitle;
    }
}

internal static class TileExtensions
{
    /// <summary>Applies setup actions to a freshly built object and returns it.</summary>
    public static T With<T>(this T value, params Action<T>[] setup)
    {
        foreach (var action in setup) action(value);
        return value;
    }
}

/// <summary>Keep Awake page: how long.</summary>
public sealed class KeepAwakeDetail
{
    public sealed record Choice(string Text, TimeSpan? Duration, bool TurnOff, ICommand Command);

    public KeepAwakeDetail(Action done)
    {
        Choice Make(string text, TimeSpan? duration, bool off = false) => new(text, duration, off, new RelayCommand(() =>
        {
            if (off) KeepAwakeService.Stop();
            else KeepAwakeService.Start(duration);
            done();
        }));
        Choices =
        [
            Make("30 minutes", TimeSpan.FromMinutes(30)),
            Make("1 hour", TimeSpan.FromHours(1)),
            Make("3 hours", TimeSpan.FromHours(3)),
            Make("Until turned off", null),
            Make("Turn off", null, off: true),
        ];
    }

    public IReadOnlyList<Choice> Choices { get; }
    public string Status => "Keep Awake: " + KeepAwakeService.Description + ". Prevents sleep, the display time-out and the idle lock.";
}

/// <summary>Screenshot page: what to capture and an optional timer.</summary>
public sealed class ScreenshotDetail : ObservableObject
{
    private int _delay;

    public ScreenshotDetail()
    {
        SelectionCommand = new RelayCommand(() => _ = ScreenshotService.TakeAsync(ScreenshotMode.Selection, _delay));
        WindowCommand = new RelayCommand(() => _ = ScreenshotService.TakeAsync(ScreenshotMode.Window, _delay));
        FullScreenCommand = new RelayCommand(() => _ = ScreenshotService.TakeAsync(ScreenshotMode.FullScreen, _delay));
    }

    public ICommand SelectionCommand { get; }
    public ICommand WindowCommand { get; }
    public ICommand FullScreenCommand { get; }

    public bool NoDelay { get => _delay == 0; set { if (value) SetDelay(0); } }
    public bool Delay3 { get => _delay == 3; set { if (value) SetDelay(3); } }
    public bool Delay5 { get => _delay == 5; set { if (value) SetDelay(5); } }
    public bool Delay10 { get => _delay == 10; set { if (value) SetDelay(10); } }

    private void SetDelay(int seconds)
    {
        _delay = seconds;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Clipboard page: the last 10 texts (memory only); a click copies one back.</summary>
public sealed class ClipboardDetail
{
    public sealed record Entry(string Preview, ICommand Command);

    public ClipboardDetail()
    {
        Entries = new ObservableCollection<Entry>(ClipboardHistory.Recent.Select(text => new Entry(Preview(text), new RelayCommand(() =>
        {
            ClipboardHistory.CopyBack(text);
            PanelHost.Instance.Close();
            Toast.Show("Copied", 1200);
        }))));
        ClearCommand = new RelayCommand(() =>
        {
            ClipboardHistory.Clear();
            Entries.Clear();
        });
    }

    public ObservableCollection<Entry> Entries { get; }
    public bool IsEmpty => Entries.Count == 0;
    public ICommand ClearCommand { get; }
    public ICommand OpenWindowsHistoryCommand { get; } = new RelayCommand(() => SystemActions.OpenSettings("clipboard"));

    private static string Preview(string text)
    {
        string line = string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length > 80 ? line[..79] + "…" : line;
    }
}
