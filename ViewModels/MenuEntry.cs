using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

/// <summary>One row of a dropdown menu: an action, a separator, a caption, or an expandable submenu.</summary>
public sealed class MenuEntry : ObservableObject
{
    private bool _expanded;

    public MenuEntry()
    {
        Command = new RelayCommand(async () =>
        {
            if (HasChildren)
            {
                IsExpanded = !IsExpanded;
                return;
            }
            if (!IsEnabled || Run is null) return;
            PanelHost.Instance.Close();
            try
            {
                await Run();
            }
            catch (Exception ex)
            {
                Log.Error($"Menu item '{Text}' failed", ex);
            }
        });
    }

    public string Text { get; init; } = "";
    public string? Shortcut { get; init; }

    /// <summary>Optional Segoe icon before the text (e.g. the administrator shield) and its tooltip.</summary>
    public string? Glyph { get; init; }
    public string? GlyphToolTip { get; init; }
    public bool IsSeparator { get; init; }

    /// <summary>Secondary, non-interactive text (explanations, section titles).</summary>
    public bool IsCaption { get; init; }

    public bool IsEnabled { get; init; } = true;
    public bool IsChecked { get; init; }
    public Func<Task>? Run { get; init; }
    public IReadOnlyList<MenuEntry>? Children { get; init; }
    public bool HasChildren => Children is { Count: > 0 };
    public bool IsAction => !IsSeparator && !IsCaption;

    public bool IsExpanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }

    public ICommand Command { get; }

    public static MenuEntry Separator() => new() { IsSeparator = true };

    public static MenuEntry Caption(string text) => new() { Text = text, IsCaption = true };

    public static MenuEntry Item(string text, Action run, string? shortcut = null, bool enabled = true, bool isChecked = false) =>
        new() { Text = text, Shortcut = shortcut, IsEnabled = enabled, IsChecked = isChecked, Run = () => { run(); return Task.CompletedTask; } };

    public static MenuEntry Item(string text, Func<Task> run, string? shortcut = null, bool enabled = true, bool isChecked = false) =>
        new() { Text = text, Shortcut = shortcut, IsEnabled = enabled, IsChecked = isChecked, Run = run };
}

public sealed class MenuPanelViewModel(IReadOnlyList<MenuEntry> entries, double width = 250)
{
    public IReadOnlyList<MenuEntry> Entries { get; } = entries;
    public double Width { get; } = width;

    /// <summary>Reserve a check-mark column when any row can be checked, like macOS menus.</summary>
    public bool HasCheckColumn { get; } = Flatten(entries).Any(e => e.IsChecked);

    private static IEnumerable<MenuEntry> Flatten(IEnumerable<MenuEntry> entries) =>
        entries.SelectMany(e => e.Children is null ? [e] : Flatten(e.Children).Prepend(e));
}
