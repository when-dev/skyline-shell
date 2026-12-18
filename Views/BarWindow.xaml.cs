using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using SkylineShell.Views.Panels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>One menu bar docked as an AppBar on one monitor. Never takes activation.</summary>
public partial class BarWindow : Window
{
    private const double MarqueeWidth = 170;
    private AppBarService? _appBar;
    private IntPtr _hwnd;
    private string? _pendingMenu;

    internal BarWindow(BarViewModel viewModel, MonitorInfo monitor)
    {
        InitializeComponent();
        DataContext = viewModel;
        Monitor = monitor;

        // Rough initial placement in DIPs; the exact physical rect is applied in SourceInitialized.
        Left = monitor.Bounds.Left / monitor.Scale;
        Top = monitor.Bounds.Top / monitor.Scale;
        Width = monitor.Bounds.Width / monitor.Scale;
        Height = 32;

        App.Theme.ThemeChanged += ApplyTheme;
        ApplyIconSize();
        App.Settings.Changed += ApplyIconSize;
    }

    /// <summary>Menu bar icon size: glyphs scale (crisp, they are vectors), tray icons are drawn at the size, items grow up to 30 px.</summary>
    private void ApplyIconSize()
    {
        double size = Math.Clamp(App.Settings.Current.MenuBarIconSize, 12, 22);
        double scale = size / 16;
        var transform = new ScaleTransform(scale, scale);
        transform.Freeze();
        Resources["BarIconTransform"] = transform;
        Resources["BarTrayIconSize"] = size;
        Resources["BarItemHeight"] = Math.Clamp(Math.Round(24 * scale), 24, 30);
    }

    internal MonitorInfo Monitor { get; set; }

    private BarViewModel ViewModel => (BarViewModel)DataContext;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(_hwnd, noActivate: true);
        WindowEffects.PrepareTransparentSurface(_hwnd);
        WindowEffects.SetRoundedCorners(_hwnd, false);
        ApplyTheme();

        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        if (Log.TraceEnabled)
        {
            int frames = 0;
            var stamp = DateTime.UtcNow;
            LayoutUpdated += (_, _) =>
            {
                frames++;
                if ((DateTime.UtcNow - stamp).TotalSeconds < 10) return;
                Log.Trace($"Bar layout passes in last 10 s: {frames}");
                frames = 0;
                stamp = DateTime.UtcNow;
            };
        }
        _appBar = new AppBarService(_hwnd);
        _appBar.FullScreenChanged += full =>
        {
            _shellFullScreen = full;
            ApplyFullScreen();
        };
        FullScreenWatcher.Changed += ApplyFullScreen;
        FullScreenWatcher.Start();
        Reposition();
    }

    internal void Reposition()
    {
        if (_appBar is null) return;
        int height = (int)Math.Round(32 * Monitor.Scale);
        _appBar.SetPosition(Monitor, height);
    }

    internal void OnTaskbarCreated() => _appBar?.OnTaskbarCreated();

    /// <summary>Display, DPI or resume: make sure explorer still has the bar, then renegotiate its rect.</summary>
    internal void Renew()
    {
        if (_appBar is null) return;
        _appBar.SetPosition(Monitor, (int)Math.Round(32 * Monitor.Scale));
        _appBar.Renew();
    }

    /// <summary>Physical bottom edge of the bar, or null while a full-screen app owns the monitor.</summary>
    internal int? GuardedBottom => _appBar is null || FullScreenActive ? null : _appBar.Bottom;

    internal bool FullScreenActive { get; private set; }

    internal void CloseBar()
    {
        _appBar?.Dispose();
        _appBar = null;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        App.Theme.ThemeChanged -= ApplyTheme;
        FullScreenWatcher.Changed -= ApplyFullScreen;
        App.Settings.Changed -= ApplyIconSize;
        _appBar?.Dispose();
        base.OnClosed(e);
    }

    private void ApplyTheme()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool acrylic = App.Theme.UseBlur && WindowEffects.SetAcrylic(_hwnd, App.Theme.BarTint);
        if (!acrylic) WindowEffects.DisableAcrylic(_hwnd);
        if (acrylic) Root.Background = Brushes.Transparent;
        else Root.SetResourceReference(Border.BackgroundProperty, "BarFallbackBrush"); // the Border's, not the window's
    }

    private bool _shellFullScreen;

    /// <summary>Explorer's ABN_FULLSCREENAPP or Skyline Shell's own check (<see cref="FullScreenWatcher"/>) for this monitor.</summary>
    private void ApplyFullScreen()
    {
        bool fullScreen = _shellFullScreen || FullScreenWatcher.CoversMonitor(Monitor.Bounds);
        if (fullScreen == FullScreenActive || _hwnd == IntPtr.Zero) return;
        // Step out of the way of full-screen apps (games, videos, presentations) like macOS does.
        FullScreenActive = fullScreen;
        if (_appBar != null) _appBar.StayBehind = fullScreen;
        Log.Trace($"Full-screen app {(fullScreen ? "opened" : "closed")} on {Monitor.DeviceName}");
        Topmost = !fullScreen;
        SetWindowPos(_hwnd, fullScreen ? HWND_BOTTOM : HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_appBar != null && _appBar.HandleMessage(msg, wParam, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            case WM_DPICHANGED:
                // Let WPF rescale first, then restore the exact AppBar rect (re-registering if explorer lost it).
                Dispatcher.BeginInvoke(() =>
                {
                    if (MonitorHelper.FromPoint(Monitor.Bounds.Left + 1, Monitor.Bounds.Top + 1) is { } current) Monitor = current;
                    Renew();
                });
                break;
        }
        return IntPtr.Zero;
    }

    private static void OpenMenu(string key, BarItem anchor, IReadOnlyList<MenuEntry> entries, double width = 250) =>
        PanelHost.Instance.Toggle(key, anchor, () => new MenuPanel { DataContext = new MenuPanelViewModel(entries, width) }, PanelAlign.Left);

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Root || e.OriginalSource is Grid { Name: "Layout" } || e.OriginalSource is StackPanel)
            PanelHost.Instance.Close();
    }

    private void Root_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        GetCursorPos(out var pt);
        PanelHost.Instance.OpenAtPoint("context", () => new MenuPanel { DataContext = new MenuPanelViewModel(SystemMenu.BarContextMenu(), 200) }, pt.X, pt.Y);
        e.Handled = true;
    }

    private void Logo_Click(object sender, RoutedEventArgs e) => OpenMenu("system", LogoItem, SystemMenu.Build(), 240);

    private void App_Click(object sender, RoutedEventArgs e)
    {
        if (AppMenus.AppMenu() is { } entries) OpenMenu("app", AppItem, entries, 240);
    }

    private async void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not BarItem item || item.DataContext is not string title) return;
        string key = "menu:" + title;
        if (PanelHost.Instance.IsOpen(key))
        {
            PanelHost.Instance.Close();
            return;
        }
        if (_pendingMenu != null) return; // a real menu is still being read
        var state = ViewModel.MenuState;
        _pendingMenu = key;
        try
        {
            if (state.Source == MenuSource.Automation && PanelHost.Instance.IsAnyOpen)
            {
                // Automation menus are opened inside the app, which needs the focus back first.
                PanelHost.Instance.Close();
                await WindowActions.FocusAndWaitAsync(state.Hwnd);
            }
            var entries = await AppMenus.BuildAsync(state, title)
                ?? [MenuEntry.Caption($"{state.AppName} did not answer in time. Try again.")];
            if (entries.Count == 0) entries = [MenuEntry.Caption("This menu is empty.")];
            // The menu row may have been regenerated while we waited for the app.
            if (PresentationSource.FromVisual(item) is null && FindMenuItem(title) is { } current) item = current;
            if (PresentationSource.FromVisual(item) is null) return;
            OpenMenu(key, item, entries, 260);
        }
        catch (Exception ex)
        {
            Log.Error($"Opening menu '{title}' failed", ex);
        }
        finally
        {
            _pendingMenu = null;
        }
    }

    private BarItem? FindMenuItem(string title)
    {
        for (int i = 0; i < Menus.Items.Count; i++)
        {
            if (Menus.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter presenter &&
                presenter.DataContext as string == title &&
                VisualTreeHelper.GetChildrenCount(presenter) > 0 && VisualTreeHelper.GetChild(presenter, 0) is BarItem bar)
                return bar;
        }
        return null;
    }

    private void TrayOverflow_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("tray-overflow", TrayOverflowItem,
            () => new TrayOverflowPanel { DataContext = new TrayOverflowContext(ViewModel.Tray) }, PanelAlign.Right);

    private void TrayOverflow_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        PanelHost.Instance.Close();
        App.ShowPreferences("Tray");
    }

    private void TrayOverflow_DragOver(object sender, DragEventArgs e) => TrayInput.ChevronDragOver(e);
    private void TrayOverflow_Drop(object sender, DragEventArgs e) => TrayInput.ChevronDrop(e);
    private void TrayList_DragOver(object sender, DragEventArgs e) => TrayInput.ListDragOver(TrayList, e, TrayModes.Show);
    private void TrayList_Drop(object sender, DragEventArgs e) => TrayInput.ListDrop(TrayList, e, TrayModes.Show);
    private void Tray_DragLeave(object sender, DragEventArgs e) => TrayInput.DragLeave(sender, e);

    private void Launcher_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LauncherItem item }) return;
        PanelHost.Instance.Close();
        LaunchService.Launch(item, forceNew: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void Launcher_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: LauncherItem item }) return;
        e.Handled = true;
        LaunchService.Launch(item, forceNew: true);
    }

    private void Layout_Click(object sender, RoutedEventArgs e) => App.KeyboardLayout.SwitchToNext();

    private void Spotlight_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("spotlight", SpotlightItem, () => new SpotlightPanel { DataContext = new SpotlightViewModel() }, PanelAlign.ScreenTop);

    private void ControlCenter_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("control-center", ControlCenterItem, () => new ControlCenterPanel { DataContext = new ControlCenterViewModel() }, PanelAlign.Right);

    private void NowPlaying_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("now-playing", NowPlayingItem, () => new NowPlayingPanel { DataContext = new NowPlayingViewModel(trackProgress: true) }, PanelAlign.Right);

    private void Wifi_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("wifi", WifiItem, () => new WifiPanel { DataContext = new WifiViewModel() }, PanelAlign.Right);

    private void Bluetooth_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("bluetooth", BluetoothItem, () => new BluetoothPanel { DataContext = new BluetoothViewModel() }, PanelAlign.Right);

    private void Sound_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("sound", SoundItem, () => new SoundPanel { DataContext = new SoundViewModel() }, PanelAlign.Right);

    private void Sound_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        App.Audio.SetVolume(App.Audio.Volume + Math.Sign(e.Delta) * 0.02f);
        e.Handled = true;
    }

    private void Brightness_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("brightness", BrightnessItem, () => new BrightnessPanel { DataContext = new BrightnessViewModel() }, PanelAlign.Right);

    private void Battery_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("battery", BatteryItem, () => new BatteryPanel { DataContext = new BatteryViewModel() }, PanelAlign.Right);

    internal void ToggleControlCenter() => ControlCenter_Click(this, new RoutedEventArgs());

    /// <summary>Self-test: the screen point (physical px) at the centre of a quick-launch item, or null.</summary>
    internal Point? LauncherPoint(string name)
    {
        var item = Descendants(this).OfType<BarItem>().FirstOrDefault(b => b.DataContext is LauncherItem l && l.Name == name && b.IsVisible);
        return item?.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    internal void ToggleClock() => Clock_Click(this, new RoutedEventArgs());

    private void Clock_Click(object sender, RoutedEventArgs e) =>
        PanelHost.Instance.Toggle("clock", ClockItem, () => new CalendarPanel { DataContext = new CalendarViewModel() }, PanelAlign.Right);

    /// <summary>Scrolls "Artist – Title" back and forth only when it does not fit (30 fps, paused at both ends).</summary>
    private void MarqueeText_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double overflow = MarqueeText.ActualWidth - MarqueeWidth;
        MarqueeHost.Width = Math.Min(MarqueeWidth, MarqueeText.ActualWidth);
        MarqueeText.BeginAnimation(Canvas.LeftProperty, null);
        Canvas.SetLeft(MarqueeText, 0);
        if (overflow <= 1) return;

        var travel = TimeSpan.FromSeconds(overflow / 25.0);
        var pause = TimeSpan.FromSeconds(2.5);
        var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(pause + travel)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(pause + travel + pause)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause + travel + pause + travel)));
        Timeline.SetDesiredFrameRate(animation, 30);
        MarqueeText.BeginAnimation(Canvas.LeftProperty, animation);
    }
}
