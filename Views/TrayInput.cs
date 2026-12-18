using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using SkylineShell.Views.Panels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// Mouse input on tray icons (in the bar and in the overflow panel): click forwarding, press-and-drag
/// reordering between bar / chevron / overflow, and Skyline Shell's own icon menu (Shift+right click).
/// </summary>
internal static class TrayInput
{
    private const string DragFormat = "SkylineShell.TrayIcon";

    private static TrayIcon? _pressed;
    private static FrameworkElement? _pressedElement;
    private static Point _pressPoint;
    private static TrayIcon? _lastLeftIcon;
    private static DateTime _lastLeftUp;

    /// <summary>True while an icon is being dragged (the overflow panel then ignores focus loss and Esc).</summary>
    public static bool Dragging { get; private set; }

    private static TrayIcon? IconOf(object sender) => (sender as FrameworkElement)?.DataContext as TrayIcon;

    // ---------------- clicks ----------------

    public static void MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IconOf(sender) is not { } icon || sender is not FrameworkElement element) return;
        e.Handled = true;
        if (e.ChangedButton == MouseButton.Left)
        {
            // Wait for the release: a press that moves becomes a drag instead of a click.
            _pressed = icon;
            _pressedElement = element;
            _pressPoint = e.GetPosition(element);
            element.CaptureMouse();
        }
    }

    public static void MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is null || _pressedElement is null || !ReferenceEquals(sender, _pressedElement)) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            return;
        }
        var delta = e.GetPosition(_pressedElement) - _pressPoint;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var icon = _pressed;
        var element = _pressedElement;
        _pressed = null;
        StartDrag(element, icon);
    }

    public static void MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (IconOf(sender) is not { } icon || sender is not FrameworkElement element) return;
        e.Handled = true;
        switch (e.ChangedButton)
        {
            case MouseButton.Left when ReferenceEquals(_pressed, icon):
                _pressed = null;
                element.ReleaseMouseCapture();
                var now = DateTime.UtcNow;
                bool doubleClick = ReferenceEquals(_lastLeftIcon, icon) && now - _lastLeftUp <= TimeSpan.FromMilliseconds(GetDoubleClickTime());
                _lastLeftIcon = icon;
                _lastLeftUp = doubleClick ? DateTime.MinValue : now;
                PanelHost.Instance.Close();
                App.TrayHost.Click(icon, 0, doubleClick);
                break;
            case MouseButton.Right when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                ShowIconMenu(element, icon);
                break;
            case MouseButton.Right:
                // Close our panel first so the app's menu is not covered and can take the foreground.
                PanelHost.Instance.Close();
                App.TrayHost.Click(icon, 1, doubleClick: false);
                break;
            case MouseButton.Middle:
                App.TrayHost.Click(icon, 2, doubleClick: false);
                break;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    public static void MouseEnter(object sender, MouseEventArgs e)
    {
        if (!Dragging && IconOf(sender) is { } icon) App.TrayHost.MouseEnter(icon);
    }

    public static void MouseLeave(object sender, MouseEventArgs e)
    {
        if (!Dragging && IconOf(sender) is { } icon) App.TrayHost.MouseLeave(icon);
    }

    /// <summary>Keyboard / UI Automation activation (mouse clicks are handled above and never raise Click).</summary>
    public static void Invoke(object sender, RoutedEventArgs e)
    {
        if (IconOf(sender) is not { } icon) return;
        PanelHost.Instance.Close();
        App.TrayHost.Click(icon, 0, doubleClick: false);
    }

    /// <summary>Lets the host answer Shell_NotifyIconGetRect and anchor v4 menus at the icon.</summary>
    public static void Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || IconOf(sender) is not { } icon) return;
        icon.ScreenRect = () =>
        {
            if (PresentationSource.FromVisual(element) is null) return null;
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return new Rect(topLeft, bottomRight);
        };
    }

    /// <summary>Skyline Shell's own menu for an icon (Shift+right click).</summary>
    public static void ShowIconMenu(FrameworkElement element, TrayIcon icon)
    {
        string mode = TrayViewModel.ModeOf(icon);
        var entries = new List<MenuEntry>
        {
            MenuEntry.Caption(TrayViewModel.SettingFor(icon)?.Name ?? icon.DisplayName),
            MenuEntry.Item("Always Show in Menu Bar", () => TrayViewModel.SetMode(icon, TrayModes.Show), isChecked: mode == TrayModes.Show),
            MenuEntry.Item("Move to Overflow", () => TrayViewModel.SetMode(icon, TrayModes.Overflow), isChecked: mode == TrayModes.Overflow),
            MenuEntry.Item("Hide", () => TrayViewModel.SetMode(icon, TrayModes.Hidden), isChecked: mode == TrayModes.Hidden),
            MenuEntry.Separator(),
            MenuEntry.Item("Reset Position", () => TrayViewModel.Reset(icon)),
            MenuEntry.Separator(),
            MenuEntry.Item("Tray Settings…", () => App.ShowPreferences("Tray")),
        };
        var view = () => (FrameworkElement)new MenuPanel { DataContext = new MenuPanelViewModel(entries, 230) };
        if (element is BarItem bar) PanelHost.Instance.Toggle("tray-menu:" + icon.SettingsKey, bar, view, PanelAlign.Left);
        else
        {
            GetCursorPos(out var pt);
            PanelHost.Instance.OpenAtPoint("tray-menu:" + icon.SettingsKey, view, pt.X, pt.Y);
        }
    }

    // ---------------- drag and drop ----------------

    private static void StartDrag(FrameworkElement element, TrayIcon icon)
    {
        element.ReleaseMouseCapture();
        Dragging = true;
        PanelHost.Instance.SetDragging(true);
        App.TrayHost.MouseLeave(icon);
        Log.Trace($"Tray drag start {icon.SettingsKey}");
        try
        {
            // OLE drag: works across the bar and the overflow panel windows; Esc cancels it.
            var result = DragDrop.DoDragDrop(element, new DataObject(DragFormat, icon), DragDropEffects.Move);
            Log.Trace($"Tray drag end: {result}");
        }
        finally
        {
            Dragging = false;
            App.Bar.Tray.ClearDropMarkers();
            PanelHost.Instance.SetDragging(false);
        }
    }

    private static TrayIcon? Dragged(DragEventArgs e) => e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as TrayIcon : null;

    /// <summary>DragOver on the bar's icon list (<paramref name="mode"/> Show) or the overflow list (Overflow).</summary>
    public static void ListDragOver(ItemsControl list, DragEventArgs e, string mode)
    {
        e.Handled = true;
        if (Dragged(e) is not { } dragged)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        var before = InsertionTarget(list, e.GetPosition(list), dragged);
        var tray = App.Bar.Tray;
        foreach (var icon in App.TrayHost.Icons) icon.DropBefore = ReferenceEquals(icon, before);
        tray.ChevronDropTarget = false;
        tray.DropAtEndVisible = mode == TrayModes.Show && before is null;
        tray.DropAtEndOverflow = mode == TrayModes.Overflow && before is null;
    }

    public static void ListDrop(ItemsControl list, DragEventArgs e, string mode)
    {
        e.Handled = true;
        if (Dragged(e) is not { } dragged) return;
        var before = InsertionTarget(list, e.GetPosition(list), dragged);
        App.Bar.Tray.ClearDropMarkers();
        TrayViewModel.Place(dragged, mode, before);
        Log.Trace($"Tray drop {dragged.SettingsKey} -> {mode} before {before?.SettingsKey ?? "end"}");
        Arrived(dragged);
    }

    public static void DragLeave(object sender, DragEventArgs e) => App.Bar.Tray.ClearDropMarkers();

    /// <summary>The chevron accepts bar icons: they move into the overflow.</summary>
    public static void ChevronDragOver(DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = Dragged(e) is null ? DragDropEffects.None : DragDropEffects.Move;
        App.Bar.Tray.ClearDropMarkers();
        App.Bar.Tray.ChevronDropTarget = e.Effects != DragDropEffects.None;
    }

    public static void ChevronDrop(DragEventArgs e)
    {
        e.Handled = true;
        App.Bar.Tray.ClearDropMarkers();
        if (Dragged(e) is not { } dragged) return;
        TrayViewModel.Place(dragged, TrayModes.Overflow, null);
        Arrived(dragged);
    }

    /// <summary>The icon whose container starts after the pointer (same row), or null for "at the end".</summary>
    private static TrayIcon? InsertionTarget(ItemsControl list, Point pointer, TrayIcon dragged)
    {
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
            var bounds = container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            bool sameRow = pointer.Y >= bounds.Top - 2 && pointer.Y <= bounds.Bottom + 2;
            bool rowAbove = pointer.Y < bounds.Top - 2;
            if (rowAbove || (sameRow && pointer.X < bounds.Left + bounds.Width / 2))
            {
                var icon = list.Items[i] as TrayIcon;
                return ReferenceEquals(icon, dragged) ? NextAfter(list, i) : icon;
            }
        }
        return null;
    }

    private static TrayIcon? NextAfter(ItemsControl list, int index) =>
        index + 1 < list.Items.Count ? list.Items[index + 1] as TrayIcon : null;

    /// <summary>Plays the 150 ms arrival animation on the moved icon.</summary>
    private static void Arrived(TrayIcon icon)
    {
        icon.JustDropped = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            icon.JustDropped = false;
        };
        timer.Start();
    }
}

/// <summary>Wires tray-icon input on elements created from the shared TrayIconTemplate (templates in a ResourceDictionary cannot declare handlers).</summary>
public static class TrayIconBehavior
{
    public static readonly DependencyProperty AttachProperty =
        DependencyProperty.RegisterAttached("Attach", typeof(bool), typeof(TrayIconBehavior), new PropertyMetadata(false, OnAttachChanged));

    public static bool GetAttach(DependencyObject element) => (bool)element.GetValue(AttachProperty);
    public static void SetAttach(DependencyObject element, bool value) => element.SetValue(AttachProperty, value);

    private static void OnAttachChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true) return;
        element.PreviewMouseDown += TrayInput.MouseDown;
        element.PreviewMouseMove += TrayInput.MouseMove;
        element.PreviewMouseUp += TrayInput.MouseUp;
        element.MouseEnter += TrayInput.MouseEnter;
        element.MouseLeave += TrayInput.MouseLeave;
        element.Loaded += TrayInput.Loaded;
        if (element is System.Windows.Controls.Primitives.ButtonBase button) button.Click += TrayInput.Invoke;
    }
}

/// <summary>DataContext of the overflow panel (not disposable, so closing the panel leaves the bar's tray intact).</summary>
public sealed record TrayOverflowContext(TrayViewModel Tray);
