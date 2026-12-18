using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using SkylineShell.Views.Panels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// The dock: a transparent window spanning the bottom of the monitor that draws the tiles, plus an acrylic
/// <see cref="DockPlateWindow"/> under them. At rest the window's region is just the plate, so the room reserved for
/// magnification and labels never blocks clicks; while the pointer is over the dock the region opens up.
/// <para>
/// Layout is one pass over all tiles (apps, separators, Downloads, Recycle Bin): each tile's size comes from the pointer
/// position (smooth cosine falloff) and the tiles are laid out side by side, centred on the dock's centre; the plate is
/// exactly as wide as the tiles. Tiles sit at fixed rest positions in a canvas and only their render transforms change,
/// so hovering costs no WPF layout. Two eased values drive everything (magnification 0..1, drop gap 0..1); the frame
/// loop runs only while one of them is moving.
/// </para>
/// </summary>
public partial class DockWindow : Window
{
    private const double BottomGap = 6; // floating distance from the screen edge
    private const int DragThreshold = 6;

    private readonly DockViewModel _vm;
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _previewCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _autoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// <summary>
    /// Runs only while the dock is hovered: Windows does not always send a mouse-leave (the pointer jumps to another
    /// window after a click, moves very fast, or leaves while the region changes), which used to leave tiles magnified.
    /// Every 120 ms it checks where the pointer really is and ends the hover when it is away from the dock.
    /// </summary>
    private readonly DispatcherTimer _hoverWatch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly List<TileState> _tiles = [];
    private readonly Eased _magnify = new(), _gap = new();
    private DockPlateWindow? _plate;
    private AppBarService? _appBar;
    private IntPtr _hwnd;
    private MonitorInfo _monitor;
    private double _scale = 1;
    private bool _hovering, _fullScreen, _hidden, _sliding, _frameLoop, _rebuildPending;
    private double _cursorX, _center, _restWidth, _plateWidth;
    private int _gapIndex = -1;
    private DockItem? _hoverItem;
    private ThumbnailWindow? _preview;
    private DockItem? _pressItem;
    private Point _pressPoint;

    /// <summary>Where the button went down, in screen pixels: a drag is judged on the pointer's real movement, so a
    /// dock window that moves or re-lays itself out under a still pointer never turns a click into a drag.</summary>
    private POINT _pressScreen;
    private DockItem? _dragItem;
    private bool _dragRemove;
    private DockDropData? _external;
    private IDataObject? _externalSource;

    private sealed class TileState
    {
        public required DockItem Item { get; init; }
        public required ContentPresenter Container { get; init; }
        public required TranslateTransform Shift { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Bounce { get; init; }
        public FrameworkElement? Dot { get; init; }
        public TranslateTransform? DotSnap { get; init; }
        public double RestCenter { get; set; }
        public double RestWidth { get; set; }
        public double Center { get; set; }
        public double Width { get; set; }
        public double Factor { get; set; } = 1;
    }

    /// <summary>A value eased towards a target over a duration (cubic ease-out), stepped by the frame loop.</summary>
    private sealed class Eased
    {
        private double _from, _target;
        private DateTime _start;
        private double _duration;

        public double Value { get; private set; }
        public double Target => _target;
        public bool Moving => Value != _target;

        public void To(double target, double milliseconds)
        {
            if (target == _target && (Moving || Value == target)) return;
            _from = Value;
            _target = target;
            _start = DateTime.UtcNow;
            _duration = Math.Max(1, milliseconds);
        }

        public void Jump(double value) => Value = _from = _target = value;

        public void Step()
        {
            if (!Moving) return;
            double t = Math.Min(1, (DateTime.UtcNow - _start).TotalMilliseconds / _duration);
            double eased = 1 - Math.Pow(1 - t, 3);
            Value = t >= 1 ? _target : _from + (_target - _from) * eased;
        }
    }

    internal DockWindow(DockViewModel viewModel, MonitorInfo monitor)
    {
        InitializeComponent();
        _vm = viewModel;
        _monitor = monitor;
        DataContext = viewModel;
        _vm.MetricsChanged += OnMetricsChanged;
        _vm.AttentionRequested += Bounce;
        _vm.AttentionEnded += StopBounce;
        _hoverWatch.Tick += (_, _) => CheckHoverStillValid();
        _vm.Activation.Refused += OnActionRefused;
        _vm.Items.CollectionChanged += (_, _) => ScheduleRebuild();
        App.Theme.ThemeChanged += ApplyTheme;
        App.Settings.Changed += OnSettingsChanged;

        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            if (_hovering && _hoverItem is { IsRunning: true } item && _dragItem is null && !_menuOpen) ShowPreview(item);
        };
        _previewCloseTimer.Tick += (_, _) =>
        {
            _previewCloseTimer.Stop();
            if (_preview is { IsMouseOver: true }) return;
            if (_hovering && _preview != null && _hoverItem == _preview.Item) return;
            ClosePreview();
        };
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            TryAutoHide();
        };

        Root.MouseMove += Root_MouseMove;
        MouseLeave += (_, _) => EndHover();
        Root.PreviewMouseLeftButtonDown += Root_PreviewMouseLeftButtonDown;
        Root.MouseLeftButtonUp += Root_MouseLeftButtonUp;
        Root.MouseRightButtonUp += Root_MouseRightButtonUp;
        Root.MouseUp += Root_MouseUp;
        Root.MouseWheel += Root_MouseWheel;
        Root.LostMouseCapture += (_, _) => CancelDrag();
        DragEnter += Window_DragOver;
        DragOver += Window_DragOver;
        DragLeave += Window_DragLeave;
        Drop += Window_Drop;
        ItemsHost.ItemContainerGenerator.StatusChanged += (_, _) => ScheduleRebuild();
        ItemsHost.SizeChanged += (_, _) => ScheduleRebuild();
        PanelHost.Instance.Closed += OnPanelClosed;

        // Rough placement in DIPs; exact physical placement happens in Layout.
        Left = monitor.Bounds.Left / monitor.Scale;
        Width = monitor.Bounds.Width / monitor.Scale;
        Height = WindowHeight;
        Top = monitor.Bounds.Bottom / monitor.Scale - Height;
    }

    private string Mode => App.Settings.Current.DockMode;
    private bool AutoHide => Mode == "AutoHide";
    private double PlateHeight => _vm.PlateHeight;
    private double Lift => _vm.IconSize * (_vm.MagnifyScale - 1);
    private double BounceHeight => Math.Round(18 * _vm.K);
    private double LabelSpace => _vm.LabelFontSize * 2 + 14;
    private double Headroom => Lift + Math.Max(LabelSpace, BounceHeight + 6);
    private double WindowHeight => Headroom + PlateHeight + BottomGap;

    /// <summary>Top of the plate (and of the tiles) in window DIPs, without the auto-hide slide.</summary>
    private double PlateTop => WindowHeight - BottomGap - PlateHeight;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(_hwnd, noActivate: true);
        WindowEffects.PrepareTransparentSurface(_hwnd);
        WindowEffects.SetRoundedCorners(_hwnd, false);
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);

        _plate = new DockPlateWindow();
        _plate.Show();
        new WindowInteropHelper(this).Owner = _plate.Handle; // the tiles always stay above their background

        _appBar = new AppBarService(_hwnd, ABE_BOTTOM, moveWindow: false);
        _appBar.FullScreenChanged += full =>
        {
            _shellFullScreen = full;
            ApplyFullScreen();
        };
        FullScreenWatcher.Changed += ApplyFullScreen;
        FullScreenWatcher.Start();
        _appBar.Register();
        ApplyTheme();
        Layout();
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
                Dispatcher.BeginInvoke(Layout, DispatcherPriority.Loaded);
                break;
        }
        return IntPtr.Zero;
    }

    internal MonitorInfo Monitor
    {
        get => _monitor;
        set
        {
            _monitor = value;
            Layout();
        }
    }

    // ---------------- window geometry ----------------

    /// <summary>Sizes the window to the monitor width at its bottom edge and re-applies everything derived from it.</summary>
    internal void Layout()
    {
        if (_hwnd == IntPtr.Zero) return;
        _scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _vm.DpiScale = _scale;
        PlateBack.CornerRadius = new CornerRadius(_vm.CornerRadius);
        PlateBack.Margin = ItemsHost.Margin = new Thickness(0, 0, 0, BottomGap);
        PlateBack.Height = ItemsHost.Height = PlateHeight;
        LabelText.FontSize = _vm.LabelFontSize;
        int height = (int)Math.Ceiling(WindowHeight * _scale);
        SetWindowPos(_hwnd, HWND_TOPMOST, _monitor.Bounds.Left, _monitor.Bounds.Bottom - height, _monitor.Bounds.Width, height, SWP_NOACTIVATE);
        if (!AutoHide && _hidden && !_sliding) SlideIn(animate: false);
        UpdateLayout();
        RebuildTiles();
        UpdateGeometry();
        if (AutoHide && !_hovering && !_hidden) _autoHideTimer.Start();
    }

    private void OnMetricsChanged() => Dispatcher.BeginInvoke(Layout, DispatcherPriority.Background);

    private void OnSettingsChanged()
    {
        // Mode changes (always visible / auto-hide / overlay) change visibility, the reservation and the region.
        Dispatcher.BeginInvoke(() =>
        {
            ApplyMode();
            UpdateGeometry();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Always visible and Overlay never hide: a dock that auto-hide had slid away comes back at once. Auto-hide starts its
    /// countdown unless the pointer is on the dock.
    /// </summary>
    private void ApplyMode()
    {
        if (!AutoHide)
        {
            _autoHideTimer.Stop();
            if (_hidden && !_sliding) SlideIn(animate: true);
            return;
        }
        if (!_hidden && !_hovering && !_menuOpen) _autoHideTimer.Start();
    }

    private RECT WindowRect()
    {
        GetWindowRect(_hwnd, out var rect);
        return rect;
    }

    /// <summary>Plate rect in window-relative physical pixels for a given plate width (at rest: no slide).</summary>
    private RECT PlateRect(double width, bool withSlide)
    {
        double left = _center - width / 2, top = PlateTop + (withSlide ? Slide.Y : 0);
        return new RECT
        {
            Left = (int)Math.Floor(left * _scale),
            Top = (int)Math.Floor(top * _scale),
            Right = (int)Math.Ceiling((left + width) * _scale),
            Bottom = (int)Math.Ceiling((top + PlateHeight) * _scale),
        };
    }

    /// <summary>The bottom reservation and the window region follow the plate's rest size.</summary>
    private void UpdateGeometry()
    {
        if (_hwnd == IntPtr.Zero || _restWidth <= 0) return;
        SyncPlateWindow();
        if (!_hovering && !_sliding && !_frameLoop && _external is null) SetRestRegion();
        int reserve = Mode == "AlwaysVisible" ? (int)Math.Ceiling((PlateHeight + BottomGap + 2) * _scale) : 0;
        _appBar?.SetPosition(_monitor, reserve);
    }

    /// <summary>Puts the acrylic window exactly under the current plate (layout width and slide).</summary>
    private void SyncPlateWindow()
    {
        if (_plate is null || _plateWidth <= 0) return;
        var window = WindowRect();
        var plate = PlateRect(_plateWidth, withSlide: true);
        _plate.Place(new RECT { Left = window.Left + plate.Left, Top = window.Top + plate.Top, Right = window.Left + plate.Right, Bottom = window.Top + plate.Bottom },
            (int)Math.Round(_vm.CornerRadius * _scale), IntPtr.Zero);
    }

    private void SetRestRegion()
    {
        var plate = PlateRect(_restWidth, withSlide: false);
        if (_hidden)
        {
            // Hidden (auto-hide): a 2 px strip at the screen edge under the plate brings the dock back.
            int h = (int)Math.Ceiling(WindowHeight * _scale);
            SetRegion(new RECT { Left = plate.Left, Top = h - 2, Right = plate.Right, Bottom = h });
            return;
        }
        SetRegion(plate);
    }

    private void SetRegion(RECT? rect)
    {
        IntPtr region = rect is { } r ? CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom) : IntPtr.Zero;
        SetWindowRgn(_hwnd, region, true);
    }

    private void ApplyTheme()
    {
        _plate?.ApplyTint();
        bool blur = App.Theme.DockUseBlur;
        if (_plate != null) _plate.Visibility = blur && !_fullScreen ? Visibility.Visible : Visibility.Hidden;
        if (blur) PlateBack.Background = new SolidColorBrush(Color.FromArgb(10, 255, 255, 255));
        else PlateBack.SetResourceReference(Border.BackgroundProperty, "DockFallbackBrush");
    }

    private bool _shellFullScreen;

    /// <summary>Explorer's ABN_FULLSCREENAPP or Skyline Shell's own check (<see cref="FullScreenWatcher"/>) for this monitor.</summary>
    private void ApplyFullScreen()
    {
        bool fullScreen = _shellFullScreen || FullScreenWatcher.CoversMonitor(_monitor.Bounds);
        if (fullScreen == _fullScreen) return;
        // Like the menu bar, step out of the way of full-screen apps and games.
        _fullScreen = fullScreen;
        Log.Trace($"Dock: full-screen app {(fullScreen ? "opened" : "closed")}");
        Visibility = fullScreen ? Visibility.Hidden : Visibility.Visible;
        if (_plate != null) _plate.Visibility = fullScreen || !App.Theme.DockUseBlur ? Visibility.Hidden : Visibility.Visible;
        if (!fullScreen) Layout();
    }

    internal void OnTaskbarCreated()
    {
        _appBar?.OnTaskbarCreated();
        _appBar?.Register();
        UpdateGeometry();
    }

    // ---------------- tile layout ----------------

    private void ScheduleRebuild()
    {
        if (_rebuildPending) return;
        _rebuildPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _rebuildPending = false;
            RebuildTiles();
            UpdateGeometry();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Rest positions: tiles side by side, centred in the window. Containers get their own transforms.</summary>
    private void RebuildTiles()
    {
        _tiles.Clear();
        double width = ItemsHost.ActualWidth > 0 ? ItemsHost.ActualWidth : ActualWidth;
        if (width <= 0) return;
        _center = width / 2;
        double pad = _vm.PlatePadding;
        var widths = _vm.Items.Select(i => i.IsSeparator ? _vm.SeparatorWidth : _vm.TileWidth).ToList();
        _restWidth = widths.Sum() + 2 * pad;
        double left = _center - _restWidth / 2 + pad;
        for (int i = 0; i < _vm.Items.Count; i++)
        {
            if (ItemsHost.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter container)
            {
                ScheduleRebuild(); // containers are not generated yet
                return;
            }
            container.ApplyTemplate();
            if (container.ContentTemplate?.FindName("IconBox", container) is not Grid box) continue;
            if (container.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
                container.RenderTransform = shift = new TranslateTransform();
            if (box.RenderTransform is not TransformGroup { Children.Count: 2 } group || group.IsFrozen)
                box.RenderTransform = group = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } };
            TranslateTransform? dotSnap = null;
            var dot = container.ContentTemplate.FindName("Dot", container) as FrameworkElement;
            if (dot != null)
            {
                if (dot.RenderTransform is not TranslateTransform snap || snap.IsFrozen) dot.RenderTransform = snap = new TranslateTransform();
                dotSnap = snap;
                if (dot.Tag is null)
                {
                    dot.Tag = "snap";
                    dot.SizeChanged += (_, _) => SnapDots(); // active (larger) dot: its centre moves
                }
            }
            container.Width = widths[i];
            container.Height = PlateHeight;
            Canvas.SetLeft(container, left);
            Canvas.SetTop(container, 0);
            _tiles.Add(new TileState
            {
                Item = _vm.Items[i],
                Container = container,
                Shift = shift,
                Scale = (ScaleTransform)group.Children[0],
                Bounce = (TranslateTransform)group.Children[1],
                Dot = dot,
                DotSnap = dotSnap,
                RestCenter = left + widths[i] / 2,
                RestWidth = widths[i],
            });
            left += widths[i];
        }
        ApplyLayout();
        AnimateNewTiles();
        if (Log.TraceEnabled && _hwnd != IntPtr.Zero)
        {
            var window = WindowRect();
            Log.Trace("Dock tiles (screen x): " + string.Join(", ", _tiles.Select(t =>
                $"{t.Item.Name}@{window.Left + (int)Math.Round(t.RestCenter * _scale)}")) + $"; plate y {window.Top + (int)Math.Round(PlateTop * _scale)}");
        }
    }

    private readonly HashSet<DockItem> _knownItems = [];
    private bool _tilesShown;

    /// <summary>Apps that appear after the dock is up (taskbar sync, drops, new windows) rise and fade in.</summary>
    private void AnimateNewTiles()
    {
        if (_tiles.Count == 0) return;
        foreach (var tile in _tiles)
        {
            if (!_knownItems.Add(tile.Item) || !_tilesShown || !tile.Item.IsApp) continue;
            var duration = new Duration(TimeSpan.FromMilliseconds(260));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tile.Container.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            var rise = new DoubleAnimation(_vm.IconSize * 0.6, 0, duration) { EasingFunction = ease };
            var bounce = tile.Bounce;
            rise.Completed += (_, _) =>
            {
                if (_bouncing.ContainsKey(tile.Item)) return;
                bounce.BeginAnimation(TranslateTransform.YProperty, null);
                bounce.Y = 0;
            };
            bounce.BeginAnimation(TranslateTransform.YProperty, rise);
            Log.Trace($"Dock: {tile.Item.Name} appears");
        }
        _knownItems.RemoveWhere(item => !_vm.Items.Contains(item));
        _tilesShown = true;
    }

    /// <summary>
    /// One pass: tile sizes from the pointer (cosine falloff over ~2.6 tiles), then positions side by side around the
    /// dock's centre, plus an optional drop gap. The plate is exactly as wide as the result, so no tile can leave it.
    /// </summary>
    private void ApplyLayout()
    {
        if (_tiles.Count == 0) return;
        double maxScale = _vm.MagnifyScale, amount = _magnify.Value, range = _vm.TileWidth * 2.6, pad = _vm.PlatePadding;
        double gapWidth = _gapIndex >= 0 ? _vm.TileWidth * _gap.Value : 0;
        double total = gapWidth + 2 * pad;
        foreach (var tile in _tiles)
        {
            double factor = 1;
            if (amount > 0 && maxScale > 1 && tile.Item.IsMagnifiable)
            {
                double d = Math.Abs(_cursorX - tile.RestCenter);
                if (d < range) factor = 1 + (maxScale - 1) * amount * (Math.Cos(Math.PI * d / range) + 1) / 2;
            }
            tile.Factor = factor;
            tile.Width = tile.RestWidth * factor;
            total += tile.Width;
        }
        double left = _center - total / 2 + pad;
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (i == _gapIndex) left += gapWidth;
            var tile = _tiles[i];
            tile.Center = left + tile.Width / 2;
            tile.Shift.X = tile.Center - tile.RestCenter;
            tile.Scale.ScaleX = tile.Scale.ScaleY = tile.Factor;
            left += tile.Width;
        }
        SnapDots();
        _plateWidth = total;
        PlateBack.Width = total;
        SyncPlateWindow();
        UpdateLabel();
    }

    /// <summary>
    /// Tiles move by fractional amounts, which would blur the 4 px running dots into ovals: shift each visible dot so its
    /// top-left corner lands exactly on a device pixel.
    /// </summary>
    private void SnapDots()
    {
        foreach (var tile in _tiles)
        {
            // A tile being removed (or regenerated) may already be out of this window's visual tree.
            if (tile.Dot is not { } dot || tile.DotSnap is not { } snap || dot.ActualWidth <= 0 || !IsAncestorOf(dot)) continue;
            snap.X = snap.Y = 0;
            var corner = dot.TransformToAncestor(this).Transform(new Point(0, 0));
            snap.X = (Math.Round(corner.X * _scale) - corner.X * _scale) / _scale;
            snap.Y = (Math.Round(corner.Y * _scale) - corner.Y * _scale) / _scale;
        }
    }

    /// <summary>Animates magnification / the drop gap; the frame loop stops as soon as nothing moves.</summary>
    private void Animate()
    {
        if (_frameLoop) return;
        _frameLoop = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        _magnify.Step();
        _gap.Step();
        if (!_gap.Moving && _gap.Value == 0) _gapIndex = -1;
        ApplyLayout();
        if (_magnify.Moving || _gap.Moving) return;
        CompositionTarget.Rendering -= OnFrame;
        _frameLoop = false;
        if (!_hovering && _external is null && _dragItem is null && !_sliding) SetRestRegion();
    }

    // ---------------- hover, magnification, labels ----------------

    private DockItem? ItemAt(object source) =>
        (source as FrameworkElement)?.DataContext as DockItem ?? (source as FrameworkContentElement)?.DataContext as DockItem;

    /// <summary>
    /// The tile under the pointer. Hit-testing the visual alone misses a tile that is bouncing (an app asking for
    /// attention moves up to 18 px, and the click lands on the plate); within the plate's band the tile is found by its
    /// x position instead.
    /// </summary>
    private DockItem? ItemUnder(MouseEventArgs e)
    {
        if (ItemAt(e.OriginalSource) is { IsSeparator: false } hit) return hit;
        var pos = e.GetPosition(ItemsHost);
        if (pos.Y < -Lift - BounceHeight || pos.Y > ItemsHost.ActualHeight) return null;
        return TileAt(pos.X) is { Item.IsSeparator: false } tile ? tile.Item : null;
    }

    /// <summary>The app window that was in front when a mouse button went down on the dock.</summary>
    private IntPtr _pressForeground;

    /// <summary>The tile under an x position (ItemsHost coordinates) in the current layout.</summary>
    private TileState? TileAt(double x) => _tiles.FirstOrDefault(t => x >= t.Center - t.Width / 2 && x < t.Center + t.Width / 2);

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        if (_hidden || _sliding || _external != null) return;
        var pos = e.GetPosition(ItemsHost);
        if (_pressItem != null && _dragItem is null && e.LeftButton == MouseButtonState.Pressed && PointerTravelled() > DragThreshold * _scale
            && (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0)
        {
            GetCursorPos(out var now);
            Log.Trace($"Dock: drag starts: pressed at {_pressScreen.X},{_pressScreen.Y}, pointer now {now.X},{now.Y}, scale {_scale}");
            StartDrag(_pressItem);
        }
        if (_dragItem != null)
        {
            UpdateDrag(pos);
            return;
        }

        // Inside the window but away from the dock (the region is open while hovering): treat as leaving.
        double slack = _vm.TileWidth;
        if (pos.X < _center - _plateWidth / 2 - slack || pos.X > _center + _plateWidth / 2 + slack || pos.Y < -Headroom)
        {
            EndHover();
            return;
        }
        if (!_hovering) BeginHover();
        _cursorX = pos.X;
        if (!_frameLoop) ApplyLayout();

        var tile = TileAt(pos.X);
        var hovered = tile?.Item;
        if (tile != null && pos.Y < _vm.TopPadding + _vm.IconSize * (1 - tile.Factor) - 4) hovered = null; // above the icon
        SetHoverItem(hovered is { IsSeparator: false } ? hovered : null);
    }

    private void BeginHover()
    {
        _hovering = true;
        _autoHideTimer.Stop();
        _hoverWatch.Start();
        SetRegion(null); // open the whole window so magnified icons and labels receive the pointer
        _magnify.To(1, 120);
        Animate();
    }

    private void EndHover()
    {
        if (!_hovering || _dragItem != null) return;
        _hovering = false;
        _hoverWatch.Stop();
        _previewTimer.Stop();
        SetHoverItem(null);
        _magnify.To(0, 180);
        Animate(); // the region returns to the plate when the shrink animation ends
        if (_preview != null)
        {
            _previewCloseTimer.Interval = TimeSpan.FromMilliseconds(_pickerOpen ? 1500 : 300);
            _previewCloseTimer.Start();
        }
        if (AutoHide) _autoHideTimer.Start();
    }

    private double PointerTravelled()
    {
        GetCursorPos(out var now);
        return Math.Sqrt(Math.Pow(now.X - _pressScreen.X, 2) + Math.Pow(now.Y - _pressScreen.Y, 2));
    }

    /// <summary>The pointer's real position (not the last mouse event): is it still over the dock's hover area?</summary>
    private bool PointerOverDock()
    {
        GetCursorPos(out var cursor);
        var window = WindowRect();
        if (cursor.X < window.Left || cursor.X >= window.Right || cursor.Y < window.Top || cursor.Y >= window.Bottom) return false;
        var pos = ItemsHost.PointFromScreen(new Point(cursor.X, cursor.Y));
        double slack = _vm.TileWidth;
        return pos.X >= _center - _plateWidth / 2 - slack && pos.X <= _center + _plateWidth / 2 + slack && pos.Y >= -Headroom;
    }

    private void CheckHoverStillValid()
    {
        if (!_hovering)
        {
            _hoverWatch.Stop();
            return;
        }
        if (_dragItem != null || _external != null || _menuOpen || PointerOverDock()) return;
        Log.Trace("Dock: the pointer left without a mouse-leave; ending the hover");
        EndHover();
    }

    private void SetHoverItem(DockItem? item)
    {
        if (item != _hoverItem)
        {
            _hoverItem = item;
            _previewTimer.Stop();
            if (_menuOpen)
            {
                // A dock menu is open: no previews or labels until it closes.
            }
            else if (item is { IsRunning: true })
            {
                // Moving between running apps while previews are open switches them immediately.
                if (_preview != null && _preview.Item != item) ShowPreview(item);
                else if (_preview is null) _previewTimer.Start();
            }
            else if (_preview != null && item != null) ClosePreview();
        }
        UpdateLabel();
    }

    private void UpdateLabel()
    {
        var tile = _hoverItem is null ? null : _tiles.FirstOrDefault(t => t.Item == _hoverItem);
        if (tile is null || _preview != null || _menuOpen || _dragItem != null || _external != null)
        {
            Label.Opacity = 0;
            return;
        }
        if (LabelText.Text != tile.Item.Name)
        {
            LabelText.Text = tile.Item.Name;
            Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        double iconTop = PlateTop + _vm.TopPadding + _vm.IconSize * (1 - tile.Factor);
        Canvas.SetLeft(Label, tile.Center - Label.DesiredSize.Width / 2);
        Canvas.SetTop(Label, iconTop - Label.DesiredSize.Height - 6);
        Label.Opacity = 1;
    }

    /// <summary>Ctrl + mouse wheel over the dock changes its size (saved, applied live).</summary>
    private void Root_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((GetAsyncKeyState(0x11) & 0x8000) == 0) return;
        e.Handled = true;
        double size = Math.Clamp(App.Settings.Current.DockIconSize + (e.Delta > 0 ? 2 : -2), 24, 64);
        if (size == App.Settings.Current.DockIconSize) return;
        App.Settings.Update(s => s.DockIconSize = size);
        Log.Trace($"Dock: size {size} px (Ctrl+wheel)");
    }

    // ---------------- previews ----------------

    /// <summary>Physical-pixel rect above the tile (above its magnified icon).</summary>
    /// <summary>Screen point (physical px) at the centre of a tile's icon at rest, for the self-test's clicks.</summary>
    internal POINT? ClickPointFor(DockItem item)
    {
        var tile = _tiles.FirstOrDefault(t => t.Item == item);
        if (tile is null) return null;
        var window = WindowRect();
        return new POINT
        {
            X = window.Left + (int)Math.Round(tile.RestCenter * _scale),
            Y = window.Top + (int)Math.Round((PlateTop + _vm.TopPadding + _vm.IconSize / 2) * _scale),
        };
    }

    /// <summary>One icon as drawn right now (window physical px, all transforms and animations applied).</summary>
    internal sealed record TileGeometry(string Name, double Top, double Bottom, double Width, double Height, double Scale, double BounceY);

    /// <summary>Measures every icon tile (Start, apps, Downloads, Recycle Bin) as it is drawn at this moment.</summary>
    internal List<TileGeometry> MeasureTiles()
    {
        var result = new List<TileGeometry>();
        foreach (var tile in _tiles)
        {
            if (tile.Item.IsSeparator || !IsAncestorOf(tile.Container)) continue;
            if (tile.Container.ContentTemplate?.FindName("IconBox", tile.Container) is not Grid box || box.ActualHeight <= 0) continue;
            var r = box.TransformToAncestor(this).TransformBounds(new Rect(box.RenderSize));
            result.Add(new TileGeometry(tile.Item.Name, r.Top * _scale, r.Bottom * _scale, r.Width * _scale, r.Height * _scale,
                tile.Scale.ScaleY, tile.Bounce.Y));
        }
        return result;
    }

    /// <summary>
    /// At rest every icon must have the same size and the same top and bottom within 1 device pixel. Returns null when
    /// that holds, else a description of the tiles that are off.
    /// </summary>
    internal string? CheckBaseline()
    {
        var tiles = MeasureTiles();
        if (tiles.Count < 2) return null;
        double top = tiles.Select(t => t.Top).OrderBy(v => v).ElementAt(tiles.Count / 2);
        double height = tiles.Select(t => t.Height).OrderBy(v => v).ElementAt(tiles.Count / 2);
        var off = tiles.Where(t => Math.Abs(t.Top - top) > 1 || Math.Abs(t.Height - height) > 1).ToList();
        return off.Count == 0 ? null : string.Join("; ", off.Select(t =>
            $"{t.Name}: top {t.Top - top:+0.0;-0.0} px, height {t.Height - height:+0.0;-0.0} px (scale {t.Scale:0.000}, bounce {t.BounceY:0.0})"));
    }

    internal bool IsPointerOverDock => PointerOverDock();

    /// <summary>True when nothing moves: no hover, no magnification frames, no drag, no slide.</summary>
    internal bool IsAtRest => !_hovering && !_frameLoop && _dragItem is null && _external is null && !_sliding && _bouncing.Count == 0;

    internal bool IsPickerOpen => _preview is { IsVisible: true };

    internal void ClosePicker() => ClosePreview();

    /// <summary>Self-test: a click on the tile without mouse input (used while UIPI blocks injected input).</summary>
    internal void SimulateClick(DockItem item, bool middle)
    {
        _pressForeground = _vm.ExternalForeground();
        HandleClick(item, newWindow: middle);
    }

    internal int PickerWindowCount => _preview?.WindowCount ?? 0;

    private RECT AnchorFor(DockItem item)
    {
        var tile = _tiles.FirstOrDefault(t => t.Item == item);
        var window = WindowRect();
        double center = tile?.Center ?? _center;
        double left = center - _vm.TileWidth / 2;
        int top = window.Top + (int)Math.Round((PlateTop + Slide.Y - (_hovering ? Lift : 0)) * _scale);
        return new RECT
        {
            Left = window.Left + (int)Math.Round(left * _scale),
            Top = top,
            Right = window.Left + (int)Math.Round((left + _vm.TileWidth) * _scale),
            Bottom = window.Top + (int)Math.Round((PlateTop + PlateHeight) * _scale),
        };
    }

    private void ShowPreview(DockItem item, IReadOnlyList<TaskWindow>? windows = null)
    {
        ClosePreview();
        Label.Opacity = 0;
        var list = windows ?? item.Windows.ToList();
        if (list.Count == 0) return;
        var preview = new ThumbnailWindow(item, list);
        preview.Finished += ClosePreview;
        preview.MouseEnter += (_, _) => _previewCloseTimer.Stop();
        preview.MouseLeave += (_, _) =>
        {
            _previewCloseTimer.Interval = TimeSpan.FromMilliseconds(_pickerOpen ? 1500 : 300);
            _previewCloseTimer.Start();
        };
        preview.Closed += (_, _) =>
        {
            if (_preview == preview) _preview = null;
            if (AutoHide && !_hovering) _autoHideTimer.Start();
        };
        _preview = preview;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        preview.ShowAbove(AnchorFor(item));
        Log.Trace($"Dock: previews for {item.Name} ({list.Count} windows) shown in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
    }

    private bool _pickerOpen;

    private void ClosePreview()
    {
        _pickerOpen = false;
        _previewCloseTimer.Interval = TimeSpan.FromMilliseconds(300);
        _previewCloseTimer.Stop();
        var preview = _preview;
        _preview = null;
        preview?.Close();
    }

    // ---------------- clicks and menus ----------------

    private void Root_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressItem = ItemUnder(e) is { IsApp: true } item ? item : null;
        _pressPoint = e.GetPosition(ItemsHost);
        GetCursorPos(out _pressScreen);
        _pressForeground = _vm.ExternalForeground(); // the dock never activates, so this is the app the user was in
        Log.Trace($"Dock: press on {_pressItem?.Name ?? "-"} at {_pressScreen.X},{_pressScreen.Y}");
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        Log.Trace($"Dock: release (pressed {_pressItem?.Name ?? "-"}, dragging {_dragItem?.Name ?? "-"})");
        if (_dragItem != null)
        {
            FinishDrag();
            return;
        }
        var pressed = _pressItem;
        _pressItem = null;
        var item = ItemUnder(e);
        if (item is null || item.IsSeparator) return;
        if (pressed != null && pressed != item) return; // pressed on one tile and released on another
        _previewTimer.Stop();
        if (item.IsDownloads)
        {
            OpenDownloads(item);
            return;
        }
        bool shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
        HandleClick(item, shift);
    }

    private void HandleClick(DockItem item, bool newWindow)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        IntPtr foreground = _pressForeground != IntPtr.Zero ? _pressForeground : _vm.ExternalForeground();
        var result = _vm.Activate(item, foreground, forceNew: newWindow);
        Log.Trace($"Dock: click on {item.Name} handled in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms" +
                  (result is null ? "" : $" ({result.State} -> {result.Action})"));
        LastClick = result;
        if (result?.Action == DockClickAction.Picker && result.Windows != null)
        {
            ShowPreview(item, result.Windows);
            _pickerOpen = true; // a picker the user asked for stays until it is used or left for a while
        }
        else if (result?.Action != DockClickAction.Debounced) ClosePreview();
        if (result?.Hung is { } hung) ShowHint(item, result.Hint ?? "", hung);
        else if (result?.Hint is { } hint) ShowHint(item, hint, null);
    }

    private void OnActionRefused(DockItem item, string hint) => ShowHint(item, hint, null);

    /// <summary>The last click's decision (the self-test reads it).</summary>
    internal DockClickResult? LastClick { get; private set; }

    /// <summary>A short explanation above the tile, with Force Quit for an app that does not respond.</summary>
    private void ShowHint(DockItem item, string text, TaskWindow? hung)
    {
        var entries = new List<MenuEntry> { MenuEntry.Caption(text) };
        if (hung != null)
        {
            entries.Add(MenuEntry.Item("Wait", () => { }));
            if (!string.Equals(hung.ExePath, AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase))
                entries.Add(MenuEntry.Item("Force Quit", () => WindowActions.ForceQuit(hung.ProcessId)));
        }
        else if (text.Contains("administrator"))
            entries.Add(MenuEntry.Item("Open Preferences…", () => App.ShowPreferences("General")));
        ClosePreview();
        Label.Opacity = 0;
        _menuOpen = true;
        _autoHideTimer.Stop();
        PanelHost.Instance.OpenAbove("dock:hint:" + item.Key, () => new MenuPanel { DataContext = new MenuPanelViewModel(entries, 280) }, AnchorFor(item));
    }

    private void OpenDownloads(DockItem item)
    {
        if (DockViewModel.DownloadsFolder is not { } folder) return;
        ClosePreview();
        Label.Opacity = 0;
        _menuOpen = true;
        _autoHideTimer.Stop();
        PanelHost.Instance.OpenAbove("dock:downloads", () => new DownloadsPanel(folder), AnchorFor(item));
    }

    private void Root_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || ItemUnder(e) is not { IsApp: true } item) return;
        ClosePreview();
        _pressForeground = _vm.ExternalForeground();
        HandleClick(item, newWindow: true);
    }

    private void Root_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Right-click on the plate between tiles: the separator's menu (Add App…, Dock Preferences…).
        var item = ItemUnder(e) ?? _vm.Items.FirstOrDefault(i => i.Key == "separator-right");
        if (item is null) return;
        e.Handled = true;
        ClosePreview();
        _previewTimer.Stop();
        Label.Opacity = 0;
        var entries = _vm.MenuFor(item);
        _menuOpen = true;
        _autoHideTimer.Stop();
        PanelHost.Instance.OpenAbove("dock:" + item.Key, () => new MenuPanel { DataContext = new MenuPanelViewModel(entries, 240) }, AnchorFor(item));
    }

    private bool _menuOpen;

    private void OnPanelClosed()
    {
        if (!_menuOpen) return;
        _menuOpen = false;
        if (AutoHide && !_hovering) _autoHideTimer.Start();
    }

    // ---------------- attention ----------------

    /// <summary>How many bounces have started (the self-test checks that dock clicks never cause one).</summary>
    internal int BounceCount { get; private set; }

    private void Bounce(DockItem item)
    {
        if (item.IsActive) return;
        if (AutoHide && _hidden) return; // like macOS, a hidden dock does not pop up; the orange dot stays
        if (_tiles.FirstOrDefault(t => t.Item == item) is not { } tile) return;
        var animation = new DoubleAnimationUsingKeyFrames { RepeatBehavior = new RepeatBehavior(3) };
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(-BounceHeight, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(440)), new BounceEase { Bounces = 1, Bounciness = 3, EasingMode = EasingMode.EaseOut }));
        // While it bounces the open region must include the headroom, then it returns to the plate.
        if (!_hovering) SetRegion(null);
        var bounce = tile.Bounce;
        animation.Completed += (_, _) =>
        {
            // Release the animation so nothing holds the icon off its baseline afterwards.
            if (bounce.HasAnimatedProperties && ReferenceEquals(_bouncing.GetValueOrDefault(item), animation))
            {
                bounce.BeginAnimation(TranslateTransform.YProperty, null);
                bounce.Y = 0;
                _bouncing.Remove(item);
            }
            if (!_hovering && !_frameLoop) SetRestRegion();
        };
        _bouncing[item] = animation;
        BounceCount++;
        Log.Trace($"Dock: {item.Name} bounces (attention requested)");
        bounce.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    private readonly Dictionary<DockItem, Timeline> _bouncing = [];

    /// <summary>The attention request ended (or the app came to the front): the icon settles back onto the baseline.</summary>
    private void StopBounce(DockItem item)
    {
        if (!_bouncing.Remove(item) || _tiles.FirstOrDefault(t => t.Item == item) is not { } tile) return;
        var bounce = tile.Bounce;
        var settle = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(120))) { EasingFunction = new QuadraticEase() };
        settle.Completed += (_, _) =>
        {
            if (_bouncing.ContainsKey(item)) return; // a new request started meanwhile
            bounce.BeginAnimation(TranslateTransform.YProperty, null);
            bounce.Y = 0;
            if (!_hovering && !_frameLoop) SetRestRegion();
        };
        bounce.BeginAnimation(TranslateTransform.YProperty, settle);
        Log.Trace($"Dock: {item.Name} stops bouncing (attention ended)");
    }

    // ---------------- drag inside the dock ----------------

    /// <summary>Insertion index among the app tiles (after Start, before the right-hand separator) for an x position.</summary>
    private int InsertionIndex(double x, DockItem? dragged)
    {
        int first = _tiles.FindIndex(t => t.Item.IsStart) + 1;
        int end = _tiles.FindIndex(t => t.Item.Key == "separator-right");
        if (end < 0) end = _tiles.Count;
        for (int i = first; i < end; i++)
        {
            if (_tiles[i].Item == dragged || _tiles[i].Item.IsSeparator) continue;
            if (x < _tiles[i].Center) return i;
        }
        return end;
    }

    private void SetGap(int index)
    {
        if (index == _gapIndex && _gap.Target == 1) return;
        if (index != _gapIndex)
        {
            _gapIndex = index;
            _gap.Jump(0);
        }
        _gap.To(index >= 0 ? 1 : 0, 150);
        Animate();
    }

    private void ClearGap()
    {
        if (_gapIndex < 0) return;
        _gap.To(0, 150);
        Animate();
    }

    private void StartDrag(DockItem item)
    {
        _dragItem = item;
        _pressItem = null;
        ClosePreview();
        _previewTimer.Stop();
        Label.Opacity = 0;
        _hovering = false;
        _magnify.To(0, 150);
        Animate();
        SetRegion(null);
        Root.CaptureMouse();
        SetTileOpacity(item, 0.35);
        Log.Trace($"Dock: dragging {item.Name}");
    }

    private void UpdateDrag(Point pos)
    {
        // Dragged well above the dock, or onto the Recycle Bin: release removes the pin (it never deletes files).
        var over = TileAt(pos.X);
        _dragRemove = _dragItem!.IsPinned && (pos.Y < -_vm.IconSize * 1.2 || (over?.Item.IsTrash == true && pos.Y > 0));
        SetTileOpacity(_dragItem, _dragRemove ? 0.1 : 0.35);
        if (_dragRemove)
        {
            ClearGap();
            return;
        }
        int index = InsertionIndex(pos.X, _dragItem);
        int own = _tiles.FindIndex(t => t.Item == _dragItem);
        if (index == own || index == own + 1) ClearGap(); // dropping here changes nothing
        else SetGap(index);
    }

    private void FinishDrag()
    {
        var item = _dragItem;
        bool remove = _dragRemove;
        var pos = Mouse.GetPosition(ItemsHost);
        int index = InsertionIndex(pos.X, item);
        var before = index < _tiles.Count ? _tiles[index].Item : null;
        int lastPin = _tiles.FindLastIndex(t => t.Item.IsPinned);
        EndDrag();
        if (item is null) return;
        if (remove)
        {
            Log.Trace($"Dock: removed {item.Name} by dragging it out");
            Poof(item, () => _vm.SetPinned(item, false));
            return;
        }
        int own = _tiles.FindIndex(t => t.Item == item);
        if (index == own || index == own + 1) return;
        // A running app dropped after the last pin stays where it is; between pins it becomes a pin.
        if (!item.IsPinned && index > lastPin + 1) return;
        _vm.MovePin(item, before is { IsPinned: true } ? before : null);
    }

    private void CancelDrag()
    {
        if (_dragItem is null) return;
        EndDrag();
    }

    private void EndDrag()
    {
        var item = _dragItem;
        _dragItem = null;
        _dragRemove = false;
        if (Root.IsMouseCaptured) Root.ReleaseMouseCapture();
        if (item != null) SetTileOpacity(item, 1);
        ClearGap();
        SettleAfterDrag();
    }

    /// <summary>After any drag: if the pointer is away from the dock, no hover, full-size icons and the plate-only region.</summary>
    private void SettleAfterDrag()
    {
        if (PointerOverDock()) return; // the next mouse move starts the hover again
        EndHover();
        if (_hovering) return;
        _magnify.To(0, 120);
        Animate(); // the frame loop restores the rest region when the icons are back to full size
    }

    private void SetTileOpacity(DockItem item, double opacity)
    {
        if (_tiles.FirstOrDefault(t => t.Item == item) is { } tile) tile.Container.Opacity = opacity;
    }

    /// <summary>Taskbar sync is about to remove these pins: play the poof on their tiles, then let it apply the removal.</summary>
    internal void PoofPins(IReadOnlyList<DockPin> pins, Action done)
    {
        var items = _vm.Items.Where(i => i.Pin is { } pin && pins.Any(p => ReferenceEquals(p, pin) || AppIdentity.SameApp(p, pin))).ToList();
        if (items.Count == 0 || !IsVisible || _hidden || _fullScreen)
        {
            done();
            return;
        }
        Log.Trace($"Dock: poof for {string.Join(", ", items.Select(i => i.Name))} (unpinned in Windows)");
        int pending = items.Count;
        foreach (var item in items)
            Poof(item, () =>
            {
                if (--pending == 0) done();
            });
    }

    /// <summary>The macOS "poof": the tile shrinks and fades, then the pin is removed.</summary>
    private void Poof(DockItem item, Action done)
    {
        if (_tiles.FirstOrDefault(t => t.Item == item) is not { } tile)
        {
            done();
            return;
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(180));
        var fade = new DoubleAnimation(0, duration);
        fade.Completed += (_, _) =>
        {
            tile.Container.BeginAnimation(OpacityProperty, null);
            tile.Container.Opacity = 1;
            done();
        };
        tile.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.4, duration));
        tile.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.4, duration));
        tile.Container.BeginAnimation(OpacityProperty, fade);
        Dispatcher.BeginInvoke(() =>
        {
            tile.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            tile.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }, DispatcherPriority.Background, null);
    }

    // ---------------- drag and drop from other apps ----------------

    private enum DropAction
    {
        None,
        Pin,
        OpenWith,
        Recycle,
    }

    /// <summary>What a drop at this position would do: pin apps at the gap, open documents with an app, recycle files.</summary>
    private (DropAction Action, DockItem? Target, int Index) Decide(DockDropData data, Point pos)
    {
        var tile = TileAt(pos.X);
        if (tile?.Item.IsTrash == true && data.Paths.Count > 0) return (DropAction.Recycle, tile.Item, -1);
        if (tile?.Item is { IsApp: true } app && data.HasDocuments) return (DropAction.OpenWith, app, -1);
        if (data.Pinnables.Count > 0 && !data.HasDocuments) return (DropAction.Pin, null, InsertionIndex(pos.X, null));
        return (DropAction.None, null, -1);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!ReferenceEquals(_externalSource, e.Data))
        {
            _externalSource = e.Data;
            _external = DockDropData.From(e.Data, materialize: false);
            Log.Trace($"Dock: drag over with {_external.Pinnables.Count} app(s), {_external.Paths.Count} path(s), formats {string.Join(",", e.Data.GetFormats().Take(8))}");
            ClosePreview();
            _hovering = false;
            Label.Opacity = 0;
            _magnify.To(0, 120);
            SetRegion(null);
            Animate();
        }
        var data = _external!;
        var pos = e.GetPosition(ItemsHost);
        var (action, target, index) = Decide(data, pos);
        foreach (var item in _vm.Items) item.IsDropTarget = action is DropAction.OpenWith or DropAction.Recycle && item == target;
        if (action == DropAction.Pin) SetGap(index);
        else ClearGap();
        _dragLeaveTimer.Stop();
        e.Effects = action switch
        {
            DropAction.Pin => Prefer(e.AllowedEffects, DragDropEffects.Copy, DragDropEffects.Link, DragDropEffects.Move), // "+" cursor
            DropAction.OpenWith => Prefer(e.AllowedEffects, DragDropEffects.Link, DragDropEffects.Copy, DragDropEffects.Move),
            DropAction.Recycle => Prefer(e.AllowedEffects, DragDropEffects.Move, DragDropEffects.Copy, DragDropEffects.Link),
            _ => DragDropEffects.None,
        };
    }

    /// <summary>The first effect the drag source allows (sources differ: Explorer allows Link, many apps do not).</summary>
    private static DragDropEffects Prefer(DragDropEffects allowed, params DragDropEffects[] order)
    {
        foreach (var effect in order)
            if ((allowed & effect) != 0) return effect;
        return DragDropEffects.None;
    }

    private DispatcherTimer? _dragLeaveTimerField;

    /// <summary>
    /// OLE sends DragLeave both when the pointer leaves and when a drag ends without a drop (refused or cancelled), and
    /// WPF also raises it between child elements: the drag is over once no DragOver follows within 150 ms.
    /// </summary>
    private DispatcherTimer _dragLeaveTimer => _dragLeaveTimerField ??= CreateDragLeaveTimer();

    private DispatcherTimer CreateDragLeaveTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_external != null) EndExternalDrag();
        };
        return timer;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        _dragLeaveTimer.Start();
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragLeaveTimer.Stop();
        var pos = e.GetPosition(ItemsHost);
        var data = DockDropData.From(e.Data, materialize: true);
        var (action, target, index) = Decide(data, pos);
        var before = index >= 0 && index < _tiles.Count && _tiles[index].Item.IsPinned ? _tiles[index].Item : null;
        e.Effects = action switch
        {
            DropAction.Pin => Prefer(e.AllowedEffects, DragDropEffects.Copy, DragDropEffects.Link, DragDropEffects.Move),
            DropAction.OpenWith => Prefer(e.AllowedEffects, DragDropEffects.Link, DragDropEffects.Copy, DragDropEffects.Move),
            DropAction.Recycle => Prefer(e.AllowedEffects, DragDropEffects.Move, DragDropEffects.Copy, DragDropEffects.Link),
            _ => DragDropEffects.None,
        };
        EndExternalDrag();
        switch (action)
        {
            case DropAction.Pin:
                Log.Trace($"Dock: pinning dropped {string.Join(", ", data.Pinnables)}");
                _vm.PinFiles(data.Pinnables, before);
                break;
            case DropAction.OpenWith when target != null:
                _vm.OpenWith(target, data.Paths);
                break;
            case DropAction.Recycle:
                Dispatcher.BeginInvoke(() => RecycleBinService.MoveToRecycleBin(data.Paths), DispatcherPriority.Background);
                break;
        }
    }

    private void EndExternalDrag()
    {
        _external = null;
        _externalSource = null;
        foreach (var item in _vm.Items) item.IsDropTarget = false;
        ClearGap();
        SettleAfterDrag();
    }

    // ---------------- auto-hide ----------------

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _autoHideTimer.Stop();
        if (_hidden && !_sliding) SlideIn(animate: true);
    }

    private void TryAutoHide()
    {
        if (!AutoHide || _hidden || _hovering || _menuOpen || _preview != null || _dragItem != null || _external != null) return;
        GetCursorPos(out var cursor);
        var window = WindowRect();
        var plate = PlateRect(_restWidth, withSlide: false);
        if (cursor.X >= window.Left + plate.Left && cursor.X < window.Left + plate.Right && cursor.Y >= window.Top + plate.Top && cursor.Y < window.Bottom)
        {
            _autoHideTimer.Start();
            return;
        }
        SlideOut();
    }

    private void SlideOut()
    {
        _hidden = true;
        SlideTo(PlateHeight + BottomGap + 2, () =>
        {
            if (!AutoHide)
            {
                SlideIn(animate: true); // the mode changed while it was sliding away
                return;
            }
            if (_plate != null) _plate.Visibility = Visibility.Hidden;
            SetRestRegion();
        });
    }

    private void SlideIn(bool animate)
    {
        _hidden = false;
        if (_plate != null && App.Theme.DockUseBlur && !_fullScreen) _plate.Visibility = Visibility.Visible;
        SetRestRegion();
        if (!animate)
        {
            Slide.BeginAnimation(TranslateTransform.YProperty, null);
            Slide.Y = 0;
            UpdateGeometry();
            return;
        }
        SlideTo(0, () =>
        {
            if (!_hovering) _autoHideTimer.Start();
        });
    }

    /// <summary>Slides the tiles (WPF transform) and moves the acrylic plate window with them, frame by frame.</summary>
    private void SlideTo(double to, Action completed)
    {
        _sliding = true;
        void OnSlideFrame(object? sender, EventArgs e) => SyncPlateWindow();
        CompositionTarget.Rendering += OnSlideFrame;
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = to > 0 ? EasingMode.EaseIn : EasingMode.EaseOut } };
        animation.Completed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnSlideFrame;
            SyncPlateWindow();
            _sliding = false;
            completed();
        };
        Slide.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    // ---------------- lifetime ----------------

    internal void CloseDock()
    {
        ClosePreview();
        _appBar?.Dispose();
        _appBar = null;
        // The plate owns this window: close this one completely first, or destroying the owner destroys it twice.
        var plate = _plate;
        _plate = null;
        Close();
        plate?.Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_frameLoop) CompositionTarget.Rendering -= OnFrame;
        _frameLoop = false;
        _vm.MetricsChanged -= OnMetricsChanged;
        _vm.AttentionRequested -= Bounce;
        _vm.AttentionEnded -= StopBounce;
        _hoverWatch.Stop();
        _vm.Activation.Refused -= OnActionRefused;
        App.Theme.ThemeChanged -= ApplyTheme;
        FullScreenWatcher.Changed -= ApplyFullScreen;
        App.Settings.Changed -= OnSettingsChanged;
        PanelHost.Instance.Closed -= OnPanelClosed;
        _appBar?.Dispose();
        base.OnClosed(e);
        if (_plate is { } plate)
        {
            _plate = null;
            Dispatcher.BeginInvoke(plate.Close);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}
