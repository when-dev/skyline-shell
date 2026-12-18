using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.ViewModels;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// Live window previews above a dock tile (hover) and the window picker (click on an app with several windows).
/// DWM thumbnails are registered when the window opens and unregistered as soon as it closes; the window itself is
/// destroyed on close, so previews cost nothing while not shown.
/// </summary>
internal sealed class ThumbnailWindow : Window
{
    private const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;
    private const double MaxThumbWidth = 220, MaxThumbHeight = 140;

    private readonly List<(TaskWindow Window, IntPtr Thumb, Border Placeholder)> _cards = [];
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
    private readonly IReadOnlyList<TaskWindow> _windows;
    private readonly DockItem _item;
    private RECT _anchor;
    private IntPtr _hwnd;

    public ThumbnailWindow(DockItem item, IReadOnlyList<TaskWindow> windows)
    {
        _item = item;
        _windows = windows;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Title = "Skyline Shell Window Previews";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 12;
        Content = new Border { Child = _row, Opacity = 0 };
    }

    public DockItem Item => _item;

    public int WindowCount => _windows.Count;

    /// <summary>Raised after the user picked or closed every window; the dock closes the previews then.</summary>
    public event Action? Finished;

    /// <summary>Shows the previews centred above <paramref name="anchor"/> (physical px).</summary>
    public void ShowAbove(RECT anchor)
    {
        _anchor = anchor;
        Show();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(_hwnd, noActivate: true);
        WindowEffects.PrepareTransparentSurface(_hwnd);
        WindowEffects.SetRoundedCorners(_hwnd, true, App.Theme.PanelBorder);
        WindowEffects.SetDarkFrame(_hwnd, App.Theme.IsDark);
        if (!(App.Theme.UseBlur && WindowEffects.SetAcrylic(_hwnd, App.Theme.PanelTint)))
            ((Border)Content).SetResourceReference(Border.BackgroundProperty, "PanelFallbackBrush");
        HwndSource.FromHwnd(_hwnd)!.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        });
        BuildCards();
    }

    private void BuildCards()
    {
        foreach (var window in _windows)
        {
            IntPtr thumb = IntPtr.Zero;
            double w = 160, h = 100;
            bool minimized = IsIconic(window.Hwnd);
            if (!minimized && DwmRegisterThumbnail(_hwnd, window.Hwnd, out thumb) == 0
                && DwmQueryThumbnailSourceSize(thumb, out var size) == 0 && size.cx > 0 && size.cy > 0)
            {
                double ratio = Math.Min(MaxThumbWidth / size.cx, MaxThumbHeight / size.cy);
                w = Math.Max(60, size.cx * ratio);
                h = Math.Max(40, size.cy * ratio);
            }
            var placeholder = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 6, 0, 0) };
            if (thumb == IntPtr.Zero)
            {
                placeholder.SetResourceReference(Border.BackgroundProperty, "ModuleBrush");
                placeholder.Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Image { Source = _item.Icon, Width = 32, Height = 32 },
                        new TextBlock { Text = minimized ? "Minimized" : "", HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) },
                    },
                };
            }
            var close = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9 },
                Width = 18,
                Height = 18,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Close window",
                Focusable = false,
            };
            close.SetResourceReference(StyleProperty, "IconButton");
            var title = new TextBlock { Text = window.Title.Length > 0 ? window.Title : _item.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var header = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            header.Children.Add(title);
            var card = new Border
            {
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2),
                Background = Brushes.Transparent,
                Width = w + 16,
                Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { header, placeholder } },
            };
            card.MouseEnter += (_, _) => card.SetResourceReference(Border.BackgroundProperty, "RowHoverBrush");
            card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
            var target = window;
            card.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && IsInside(d, close)) return;
                DockViewModel.Focus(target);
                Finished?.Invoke();
            };
            close.Click += (_, _) =>
            {
                WindowActions.Close(target.Hwnd);
                RemoveCard(target);
            };
            _row.Children.Add(card);
            _cards.Add((window, thumb, placeholder));
        }
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, container)) return true;
        return false;
    }

    private void RemoveCard(TaskWindow window)
    {
        int index = _cards.FindIndex(c => c.Window == window);
        if (index < 0) return;
        if (_cards[index].Thumb != IntPtr.Zero) DwmUnregisterThumbnail(_cards[index].Thumb);
        _row.Children.RemoveAt(index);
        _cards.RemoveAt(index);
        if (_cards.Count == 0)
        {
            Finished?.Invoke();
            return;
        }
        Dispatcher.BeginInvoke(Place, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Place();
        var root = (Border)Content;
        root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
    }

    /// <summary>Positions the window above the anchor and the DWM thumbnails over their placeholders.</summary>
    private void Place()
    {
        if (_hwnd == IntPtr.Zero) return;
        UpdateLayout();
        var monitor = MonitorHelper.FromPoint(_anchor.Left + _anchor.Width / 2, _anchor.Top);
        double scale = monitor?.Scale ?? 1;
        int w = (int)Math.Ceiling(ActualWidth * scale), h = (int)Math.Ceiling(ActualHeight * scale);
        var bounds = monitor?.Bounds ?? _anchor;
        int x = Math.Clamp(_anchor.Left + (_anchor.Width - w) / 2, bounds.Left + 8, Math.Max(bounds.Left + 8, bounds.Right - 8 - w));
        int y = Math.Max(bounds.Top + 8, _anchor.Top - h - 8);
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

        foreach (var (_, thumb, placeholder) in _cards)
        {
            if (thumb == IntPtr.Zero) continue;
            var topLeft = placeholder.TranslatePoint(new Point(0, 0), this);
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new RECT
                {
                    Left = (int)Math.Round(topLeft.X * scale),
                    Top = (int)Math.Round(topLeft.Y * scale),
                    Right = (int)Math.Round((topLeft.X + placeholder.Width) * scale),
                    Bottom = (int)Math.Round((topLeft.Y + placeholder.Height) * scale),
                },
                opacity = 255,
                fVisible = 1,
                fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        foreach (var card in _cards)
            if (card.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(card.Thumb);
        _cards.Clear();
        base.OnClosed(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx, cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out SIZE size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
}
