using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

public sealed class SpotlightResult : ObservableObject
{
    private ImageSource? _icon;
    private bool _selected;

    internal SpotlightResult(SearchItem item)
    {
        Item = item;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Subtitle = item.Kind switch
        {
            SearchKind.App => "Application",
            SearchKind.Calculation => "Press Enter to copy the result",
            _ => (Path.GetDirectoryName(item.Target) ?? "").Replace(home, "~", StringComparison.OrdinalIgnoreCase),
        };
        KindText = item.Kind switch { SearchKind.App => "App", SearchKind.Folder => "Folder", SearchKind.File => "File", _ => "" };
    }

    internal SearchItem Item { get; }
    public string Title => Item.Kind == SearchKind.Calculation ? "= " + Item.Name : Item.Name;
    public string Subtitle { get; }
    public string KindText { get; }
    public bool IsCalculation => Item.Kind == SearchKind.Calculation;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (Set(ref _icon, value)) OnPropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => _icon != null;

    public bool IsSelected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    internal string? IconSource => Item.Kind switch
    {
        SearchKind.App => @"shell:AppsFolder\" + Item.Target,
        SearchKind.File or SearchKind.Folder => Item.Target,
        _ => null,
    };
}

/// <summary>Spotlight-style search. Everything it holds is released when the panel closes.</summary>
public sealed class SpotlightViewModel : ObservableObject, IDisposable
{
    private const int MaxResults = 8;
    private readonly SearchIndex _index = SearchIndex.Open();
    private readonly DispatcherTimer _debounce;
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private string _query = "";
    private int _selected;

    public SpotlightViewModel()
    {
        _debounce = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            RunQuery();
        };
        var dispatcher = Application.Current.Dispatcher;
        _index.Updated += () => dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(Status));
            if (_query.Length > 0) RunQuery();
        });
    }

    public ObservableCollection<SpotlightResult> Results { get; } = [];
    public bool HasResults => Results.Count > 0;

    public string Status => _query.Length == 0 ? "" : Results.Count == 0
        ? (_index.Indexing ? "Indexing…" : "No results")
        : (_index.Indexing ? "Indexing…" : "");

    public string Query
    {
        get => _query;
        set
        {
            if (!Set(ref _query, value)) return;
            _debounce.Stop();
            _debounce.Start();
        }
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        Select((_selected + delta + Results.Count) % Results.Count);
    }

    public void OpenSelected(bool reveal)
    {
        if (_selected >= 0 && _selected < Results.Count) Open(Results[_selected], reveal);
    }

    public void Open(SpotlightResult result, bool reveal = false)
    {
        var item = result.Item;
        PanelHost.Instance.Close();
        switch (item.Kind)
        {
            case SearchKind.Calculation:
                try { Clipboard.SetText(item.Target); } catch { }
                break;
            case SearchKind.App:
                SystemActions.Open("explorer.exe", @"shell:AppsFolder\" + item.Target);
                break;
            case SearchKind.File or SearchKind.Folder when reveal:
                SystemActions.Open("explorer.exe", $"/select,\"{item.Target}\"");
                break;
            default:
                SystemActions.Open(item.Target);
                break;
        }
    }

    private void RunQuery()
    {
        var items = _index.Query(_query, MaxResults);
        Results.Clear();
        foreach (var item in items) Results.Add(new SpotlightResult(item));
        Select(0);
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(Status));
        foreach (var result in Results.ToList())
        {
            if (result.IconSource is not { } source) continue;
            if (_icons.TryGetValue(source, out var cached))
            {
                result.Icon = cached;
                continue;
            }
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (!Results.Contains(result)) return;
                var icon = ShellIcons.Get(source, 32);
                _icons[source] = icon;
                result.Icon = icon;
            });
        }
    }

    private void Select(int index)
    {
        _selected = index;
        for (int i = 0; i < Results.Count; i++) Results[i].IsSelected = i == index;
    }

    public void Dispose()
    {
        _debounce.Stop();
        _index.Dispose();
        Results.Clear();
        _icons.Clear();
        MemoryTrimmer.Schedule(1500);
    }
}
