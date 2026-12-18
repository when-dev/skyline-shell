using System.Windows.Input;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.Views;
using SkylineShell.Views.Panels;

namespace SkylineShell.ViewModels;

/// <summary>The logo menu and the bar's right-click menu.</summary>
internal static class SystemMenu
{
    public static IReadOnlyList<MenuEntry> Build() =>
    [
        MenuEntry.Item("About This PC", () => Centered("about-pc", () => new AboutPanel { DataContext = AboutViewModel.ForPc() })),
        MenuEntry.Separator(),
        MenuEntry.Item("System Settings…", () => SystemActions.OpenSettings()),
        MenuEntry.Item("Task Manager…", SystemActions.TaskManager, "Ctrl+Shift+Esc"),
        MenuEntry.Separator(),
        MenuEntry.Item("Skyline Shell Preferences…", App.ShowPreferences),
        MenuEntry.Separator(),
        MenuEntry.Item("Sleep", SystemActions.Sleep),
        MenuEntry.Item("Restart…", () => Confirm("Restart", "Are you sure you want to restart your computer now?",
            "Unsaved work in open apps may be lost.", "Restart", SystemActions.Restart)),
        MenuEntry.Item("Shut Down…", () => Confirm("ShutDown", "Are you sure you want to shut down your computer now?",
            "Unsaved work in open apps may be lost.", "Shut Down", SystemActions.ShutDown)),
        MenuEntry.Separator(),
        MenuEntry.Item("Lock Screen", SystemActions.Lock, "Win+L"),
    ];

    public static IReadOnlyList<MenuEntry> BarContextMenu() =>
    [
        MenuEntry.Item("Preferences…", App.ShowPreferences),
        MenuEntry.Separator(),
        MenuEntry.Item("Quit Skyline Shell", App.Quit),
    ];

    private static void Confirm(string key, string title, string message, string confirmText, Action action) =>
        Centered("confirm-" + key, () => new ConfirmPanel { DataContext = new ConfirmViewModel(title, message, confirmText, action) });

    private static void Centered(string key, Func<System.Windows.FrameworkElement> create)
    {
        NativeMethods.GetCursorPos(out var pt);
        PanelHost.Instance.OpenCentered(key, create, pt.X, pt.Y);
    }
}

public sealed class ConfirmViewModel(string title, string message, string confirmText, Action action)
{
    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ConfirmText { get; } = confirmText;

    public ICommand ConfirmCommand { get; } = new RelayCommand(() =>
    {
        PanelHost.Instance.Close();
        action();
    });

    public ICommand CancelCommand { get; } = new RelayCommand(PanelHost.Instance.Close);
}
