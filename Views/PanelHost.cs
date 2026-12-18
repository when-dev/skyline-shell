using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;

namespace SkylineShell.Views;

internal enum PanelAlign
{
    Left,
    Right,
    ScreenCenter,

    /// <summary>Horizontally centred, near the top of the screen (Spotlight).</summary>
    ScreenTop,

    /// <summary>Centred on the anchor and opening upwards (dock menus).</summary>
    Above,
}

/// <summary>
/// Owns the single dropdown window. Panels are built on demand and their view models disposed
/// on close; the window itself is destroyed after a period without use.
/// </summary>
internal sealed class PanelHost
{
    private static readonly TimeSpan DestroyAfter = TimeSpan.FromSeconds(20);

    private PanelWindow? _window;
    private string? _key;
    private BarItem? _anchor;
    private DispatcherTimer? _destroyTimer;

    public static PanelHost Instance { get; } = new();

    public bool IsOpen(string key) => _window is { IsVisible: true } && _key == key;

    public bool IsAnyOpen => _window is { IsVisible: true };

    /// <summary>Raised whenever an open panel closes.</summary>
    public event Action? Closed;

    private bool _stickyBeforeDrag;

    /// <summary>While a tray icon is dragged the open panel must survive focus changes.</summary>
    public void SetDragging(bool dragging)
    {
        if (_window is null) return;
        if (dragging)
        {
            _stickyBeforeDrag = !_window.DismissOnDeactivate;
            _window.DismissOnDeactivate = false;
            return;
        }
        _window.DismissOnDeactivate = !_stickyBeforeDrag;
        if (_window.IsVisible) _window.Activate(); // so the next click outside closes it again
    }

    /// <summary>Opens the panel below a bar item, or closes it when it is already open.</summary>
    public void Toggle(string key, BarItem anchor, Func<FrameworkElement> createView, PanelAlign align)
    {
        if (IsOpen(key))
        {
            Close();
            return;
        }
        var rect = AnchorRect(anchor);
        Open(key, createView, rect, align);
        SetAnchor(anchor);
    }

    /// <summary>Opens a panel with its top-left corner at a physical screen point (context menus).</summary>
    public void OpenAtPoint(string key, Func<FrameworkElement> createView, int x, int y)
    {
        Open(key, createView, new NativeMethods.RECT { Left = x, Top = y, Right = x, Bottom = y }, PanelAlign.Left, gap: 0);
        SetAnchor(null);
    }

    /// <summary>
    /// Opens a panel centred horizontally on the monitor containing the point (dialogs).
    /// <paramref name="sticky"/> dialogs ignore focus loss: when opened later than the user's click
    /// (e.g. "app hasn't quit") Windows may refuse to keep them in the foreground.
    /// </summary>
    public void OpenCentered(string key, Func<FrameworkElement> createView, int x, int y, bool sticky = false)
    {
        Open(key, createView, new NativeMethods.RECT { Left = x, Top = y, Right = x, Bottom = y }, PanelAlign.ScreenCenter, sticky: sticky);
        SetAnchor(null);
    }

    /// <summary>Opens a panel centred above a physical-pixel anchor rect (dock tiles).</summary>
    public void OpenAbove(string key, Func<FrameworkElement> createView, NativeMethods.RECT anchor)
    {
        if (IsOpen(key))
        {
            Close();
            return;
        }
        Open(key, createView, anchor, PanelAlign.Above, gap: 10);
        SetAnchor(null);
    }

    public void Close()
    {
        if (_window is null) return;
        bool wasVisible = _window.IsVisible;
        Log.Trace($"Panel '{_key}' closing (visible={wasVisible})");
        _window.Hide();
        SetAnchor(null);
        ReleaseContent();
        _key = null;
        if (!wasVisible) return;
        Closed?.Invoke();

        _destroyTimer ??= CreateDestroyTimer();
        _destroyTimer.Stop();
        _destroyTimer.Start();
        MemoryTrimmer.Schedule();
    }

    private void Open(string key, Func<FrameworkElement> createView, NativeMethods.RECT anchor, PanelAlign align, int gap = 5, bool sticky = false)
    {
        _destroyTimer?.Stop();
        ReleaseContent();
        if (_window is null)
        {
            _window = new PanelWindow();
            _window.Dismissed += Close;
        }

        FrameworkElement view;
        try
        {
            view = createView();
        }
        catch (Exception ex)
        {
            Log.Error($"Creating panel '{key}' failed", ex);
            Close();
            return;
        }
        _window.SetPanelContent(view);
        _window.DismissOnDeactivate = !sticky;
        _key = key;

        var monitor = MonitorHelper.FromPoint(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2);
        double scale = monitor?.Scale ?? 1.0;
        var bounds = monitor?.Bounds ?? anchor;
        var size = _window.MeasurePanel();
        int w = (int)Math.Ceiling(size.Width * scale);
        int h = (int)Math.Ceiling(size.Height * scale);
        int margin = (int)Math.Round(8 * scale);

        int x = align switch
        {
            PanelAlign.Right => anchor.Right - w,
            PanelAlign.Above => anchor.Left + (anchor.Width - w) / 2,
            PanelAlign.ScreenCenter or PanelAlign.ScreenTop => bounds.Left + (bounds.Width - w) / 2,
            _ => anchor.Left,
        };
        int y = align switch
        {
            PanelAlign.ScreenCenter => bounds.Top + (bounds.Height - h) / 3,
            PanelAlign.ScreenTop => bounds.Top + bounds.Height / 5,
            PanelAlign.Above => anchor.Top - (int)Math.Round(gap * scale) - h,
            _ => anchor.Bottom + (int)Math.Round(gap * scale),
        };
        x = Math.Clamp(x, bounds.Left + margin, Math.Max(bounds.Left + margin, bounds.Right - margin - w));
        y = Math.Min(y, Math.Max(bounds.Top, bounds.Bottom - margin - h));

        _window.ShowAt(x, y, scale);
        Log.Trace($"Panel '{key}' shown at {x},{y} size {w}x{h}");
        if (align == PanelAlign.Above)
        {
            // Opening upwards needs the real height, known only once the panel has laid itself out.
            var window = _window;
            window.Dispatcher.BeginInvoke(() =>
            {
                if (!window.IsVisible || _key != key) return;
                int realW = (int)Math.Ceiling(window.ActualWidth * scale), realH = (int)Math.Ceiling(window.ActualHeight * scale);
                int left = Math.Clamp(anchor.Left + (anchor.Width - realW) / 2, bounds.Left + margin, Math.Max(bounds.Left + margin, bounds.Right - margin - realW));
                int top = Math.Max(bounds.Top + margin, anchor.Top - (int)Math.Round(gap * scale) - realH);
                window.ShowAt(left, top, scale);
                Log.Trace($"Panel '{key}' placed above its anchor at {left},{top} size {realW}x{realH}");
            }, DispatcherPriority.Loaded);
        }
    }

    private void SetAnchor(BarItem? anchor)
    {
        if (_anchor != null && !ReferenceEquals(_anchor, anchor)) _anchor.IsActive = false;
        _anchor = anchor;
        if (anchor != null) anchor.IsActive = true;
    }

    private void ReleaseContent()
    {
        if (_window?.PanelContent is not { } view) return;
        if (view.DataContext is IDisposable disposable)
        {
            try { disposable.Dispose(); }
            catch (Exception ex) { Log.Error("Disposing panel view model failed", ex); }
        }
        view.DataContext = null;
        _window.SetPanelContent(null);
    }

    private DispatcherTimer CreateDestroyTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = DestroyAfter };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_window is { IsVisible: false })
            {
                _window.Close();
                _window = null;
                MemoryTrimmer.Schedule(500);
            }
        };
        return timer;
    }

    /// <summary>Physical-pixel rect of the item horizontally, with the bar's bottom edge vertically.</summary>
    private static NativeMethods.RECT AnchorRect(FrameworkElement anchor)
    {
        var topLeft = anchor.PointToScreen(new Point(0, 0));
        var bottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        var rect = new NativeMethods.RECT
        {
            Left = (int)Math.Round(topLeft.X),
            Top = (int)Math.Round(topLeft.Y),
            Right = (int)Math.Round(bottomRight.X),
            Bottom = (int)Math.Round(bottomRight.Y),
        };
        if (Window.GetWindow(anchor) is { } window &&
            NativeMethods.GetWindowRect(new WindowInteropHelper(window).Handle, out var barRect))
        {
            rect.Bottom = barRect.Bottom;
        }
        return rect;
    }
}
