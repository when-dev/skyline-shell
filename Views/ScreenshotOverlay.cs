using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkylineShell.Interop;
using SkylineShell.Services;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// Full-monitor overlay for Selection and Window screenshots: shows the frozen capture, dimmed, and lets the user drag a
/// rectangle (Selection) or click the highlighted window (Window). Right-click or Esc cancels. Returns the chosen area in
/// the capture's physical pixels.
/// </summary>
internal sealed class ScreenshotOverlay : Window
{
    private readonly BitmapSource _screen;
    private readonly MonitorInfo _monitor;
    private readonly ScreenshotMode _mode;
    private readonly IReadOnlyList<Int32Rect> _windows;
    private readonly TaskCompletionSource<Int32Rect?> _result = new();
    private readonly Canvas _canvas = new();
    private readonly Rectangle _dimTop = Dim(), _dimLeft = Dim(), _dimRight = Dim(), _dimBottom = Dim();
    private readonly Rectangle _frame = new() { Stroke = Brushes.White, StrokeThickness = 1, StrokeDashArray = [4, 3], Visibility = Visibility.Collapsed };
    private readonly TextBlock _size = new() { Foreground = Brushes.White, FontSize = 12, Background = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)), Padding = new Thickness(5, 2, 5, 2), Visibility = Visibility.Collapsed };
    private Point? _start;
    private Int32Rect? _hovered;
    private double _scale = 1;

    private ScreenshotOverlay(BitmapSource screen, MonitorInfo monitor, ScreenshotMode mode, IReadOnlyList<Int32Rect> windows)
    {
        _screen = screen;
        _monitor = monitor;
        _mode = mode;
        _windows = windows;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Title = "Skyline Shell Screenshot";
        Cursor = mode == ScreenshotMode.Selection ? Cursors.Cross : Cursors.Hand;
        var image = new Image { Source = screen, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var root = new Grid();
        root.Children.Add(image);
        root.Children.Add(_canvas);
        foreach (var dim in new[] { _dimTop, _dimLeft, _dimRight, _dimBottom }) _canvas.Children.Add(dim);
        _canvas.Children.Add(_frame);
        _canvas.Children.Add(_size);
        Content = root;
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonUp += (_, _) => Finish(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
        };
        Deactivated += (_, _) => Finish(null);
    }

    public static Task<Int32Rect?> PickAsync(BitmapSource screen, MonitorInfo monitor, ScreenshotMode mode, IReadOnlyList<Int32Rect> windows)
    {
        var overlay = new ScreenshotOverlay(screen, monitor, mode, windows);
        overlay.Show();
        overlay.Activate();
        return overlay._result.Task;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var b = _monitor.Bounds;
        SetWindowPos(hwnd, HWND_TOPMOST, b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top, 0);
        _scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Highlight(null);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _scale = newDpi.DpiScaleX;
    }

    private static Rectangle Dim() => new() { Fill = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), IsHitTestVisible = false };

    /// <summary>Dims everything outside <paramref name="area"/> (physical px; null dims the whole screen).</summary>
    private void Highlight(Int32Rect? area)
    {
        double w = ActualWidth > 0 ? ActualWidth : _screen.PixelWidth / _scale, h = ActualHeight > 0 ? ActualHeight : _screen.PixelHeight / _scale;
        var r = area is { } a ? new Rect(a.X / _scale, a.Y / _scale, a.Width / _scale, a.Height / _scale) : new Rect(0, 0, 0, 0);
        Place(_dimTop, 0, 0, w, r.Top);
        Place(_dimBottom, 0, r.Bottom, w, h - r.Bottom);
        Place(_dimLeft, 0, r.Top, r.Left, r.Height);
        Place(_dimRight, r.Right, r.Top, w - r.Right, r.Height);
        if (area is null)
        {
            Place(_dimTop, 0, 0, w, h);
            _frame.Visibility = _size.Visibility = Visibility.Collapsed;
            return;
        }
        Place(_frame, r.Left, r.Top, r.Width, r.Height);
        _frame.Visibility = Visibility.Visible;
        _size.Text = $"{area.Value.Width} × {area.Value.Height}";
        Canvas.SetLeft(_size, r.Left);
        Canvas.SetTop(_size, Math.Max(0, r.Top - 22));
        _size.Visibility = Visibility.Visible;
    }

    private static void Place(FrameworkElement element, double x, double y, double w, double h)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, w);
        element.Height = Math.Max(0, h);
    }

    private Int32Rect ToPixels(Point a, Point b)
    {
        int x1 = (int)Math.Round(Math.Min(a.X, b.X) * _scale), y1 = (int)Math.Round(Math.Min(a.Y, b.Y) * _scale);
        int x2 = (int)Math.Round(Math.Max(a.X, b.X) * _scale), y2 = (int)Math.Round(Math.Max(a.Y, b.Y) * _scale);
        x1 = Math.Clamp(x1, 0, _screen.PixelWidth);
        x2 = Math.Clamp(x2, 0, _screen.PixelWidth);
        y1 = Math.Clamp(y1, 0, _screen.PixelHeight);
        y2 = Math.Clamp(y2, 0, _screen.PixelHeight);
        return new Int32Rect(x1, y1, x2 - x1, y2 - y1);
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (_mode != ScreenshotMode.Selection) return;
        _start = e.GetPosition(this);
        CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_mode == ScreenshotMode.Selection)
        {
            if (_start is { } start) Highlight(ToPixels(start, pos));
            return;
        }
        // Window mode: the top-most window (at capture time) under the pointer.
        int px = (int)(pos.X * _scale), py = (int)(pos.Y * _scale);
        var hit = _windows.Cast<Int32Rect?>().FirstOrDefault(w => px >= w!.Value.X && px < w.Value.X + w.Value.Width && py >= w.Value.Y && py < w.Value.Y + w.Value.Height);
        if (!Equals(hit, _hovered))
        {
            _hovered = hit;
            Highlight(hit);
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == ScreenshotMode.Selection)
        {
            if (_start is not { } start) return;
            ReleaseMouseCapture();
            var area = ToPixels(start, e.GetPosition(this));
            Finish(area.Width > 3 && area.Height > 3 ? area : null);
            return;
        }
        OnMove(sender, e);
        Finish(_hovered);
    }

    private void Finish(Int32Rect? area)
    {
        if (_result.Task.IsCompleted) return;
        _result.TrySetResult(area);
        Close();
    }
}

/// <summary>A short message under the menu bar's right end ("Saved", countdowns). Never takes the focus.</summary>
internal static class Toast
{
    private static Window? _window;
    private static TextBlock? _text;
    private static System.Windows.Threading.DispatcherTimer? _timer;

    public static void Show(string message, int milliseconds)
    {
        if (_window is null)
        {
            _text = new TextBlock { FontSize = 13, Margin = new Thickness(14, 8, 14, 8) };
            _text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var border = new Border { CornerRadius = new CornerRadius(10), Child = _text, BorderThickness = new Thickness(1) };
            border.SetResourceReference(Border.BackgroundProperty, "PanelFallbackBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "PanelInnerBorderBrush");
            _window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = border,
                Title = "Skyline Shell Toast",
            };
            _window.SetResourceReference(Window.FontFamilyProperty, "UiFont");
            _window.SourceInitialized += (_, _) => WindowEffects.SetToolWindow(new WindowInteropHelper(_window).Handle, noActivate: true);
            _window.SizeChanged += (_, _) => Place();
        }
        _text!.Text = message;
        if (!_window.IsVisible) _window.Show();
        Place();
        _timer ??= new System.Windows.Threading.DispatcherTimer();
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public static void Hide()
    {
        _timer?.Stop();
        _window?.Hide();
    }

    /// <summary>The toast's text while it is shown (the self-test reads it).</summary>
    public static string? Visible => _window is { IsVisible: true } ? _text?.Text : null;

    private static void OnTick(object? sender, EventArgs e) => Hide();

    private static void Place()
    {
        if (_window is null) return;
        var area = SystemParameters.WorkArea;
        _window.Left = area.Right - _window.ActualWidth - 12;
        _window.Top = area.Top + 8;
    }
}
