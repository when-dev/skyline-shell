using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.Services;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// macOS-style notification banners at the top right, under the menu bar: app icon, app name and time, title (the
/// sender) and the message. Newest on top, at most 3; each slides in, stays 6 s (longer while the pointer is on it) and
/// fades out. A click opens the app and removes the notification; × dismisses it. The window never takes the focus,
/// and nothing is shown while a full-screen app or game is in front (the notification still goes to the list).
/// </summary>
internal sealed class NotificationBanners : Window
{
    private const double CardWidth = 356;
    private static NotificationBanners? _instance;
    private readonly StackPanel _stack = new() { Margin = new Thickness(12, 8, 18, 18) };

    private NotificationBanners()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Skyline Shell Notifications";
        UseLayoutRounding = true;
        SetResourceReference(FontFamilyProperty, "UiFont");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Content = _stack;
        SizeChanged += (_, _) => Place();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(hwnd, noActivate: true);
        HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        });
    }

    /// <summary>Shows a banner for a notification that just arrived.</summary>
    public static void Show(AppNotification item)
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && WindowActions.IsFullScreen(foreground))
        {
            Log.Trace($"Notification banner for {item.AppName} skipped: a full-screen app is in front");
            return;
        }
        _instance ??= new NotificationBanners();
        _instance.Add(item);
    }

    /// <summary>Removes every banner (the feature was turned off).</summary>
    public static void CloseAll()
    {
        _instance?.Close();
        _instance = null;
    }

    /// <summary>The banners on screen (the self-test and diagnostics read it).</summary>
    internal static int Count => _instance?._stack.Children.Count ?? 0;

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth;
        Top = area.Top;
    }

    private void Add(AppNotification item)
    {
        var card = BuildCard(item);
        _stack.Children.Insert(0, card);
        while (_stack.Children.Count > 3) _stack.Children.RemoveAt(_stack.Children.Count - 1);
        if (!IsVisible) Show();
        Place();

        // Slide in from the right and fade in.
        var slide = new TranslateTransform(40, 0);
        card.RenderTransform = slide;
        card.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dismiss(card);
        };
        card.MouseEnter += (_, _) => timer.Stop();
        card.MouseLeave += (_, _) =>
        {
            timer.Interval = TimeSpan.FromSeconds(3);
            timer.Start();
        };
        card.Unloaded += (_, _) => timer.Stop();
        timer.Start();
    }

    private void Dismiss(FrameworkElement card)
    {
        if (!_stack.Children.Contains(card)) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            _stack.Children.Remove(card);
            if (_stack.Children.Count == 0) Hide();
        };
        card.BeginAnimation(OpacityProperty, fade);
    }

    private FrameworkElement BuildCard(AppNotification item)
    {
        var icon = new Image { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        string path = @"shell:AppsFolder\" + item.Aumid;
        IconLoader.Load<ImageSource>("notification|" + item.Aumid, () => ShellIcons.Get(path, 64), image => icon.Source = image);

        var app = Text(item.AppName.ToUpperInvariant(), 11, secondary: true);
        app.TextTrimming = TextTrimming.CharacterEllipsis;
        var time = Text(item.TimeText, 11, secondary: true);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(time, Dock.Right);
        header.Children.Add(time);
        header.Children.Add(app);

        var title = Text(item.Title, 13.5);
        title.FontWeight = FontWeights.SemiBold;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var body = Text(item.Body, 13);
        body.TextWrapping = TextWrapping.Wrap;
        body.TextTrimming = TextTrimming.CharacterEllipsis;
        body.MaxHeight = 13 * 1.35 * 3; // three lines
        if (item.Body.Length == 0) body.Visibility = Visibility.Collapsed;

        var texts = new StackPanel();
        texts.Children.Add(header);
        texts.Children.Add(title);
        texts.Children.Add(body);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(texts);

        var card = new Border
        {
            Width = CardWidth,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 12, 14, 13),
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(1),
            Child = row,
            Cursor = Cursors.Hand,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.28 },
            ToolTip = item.Body.Length > 0 ? $"{item.Title}\n{item.Body}" : item.Title,
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelFallbackBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "PanelInnerBorderBrush");
        AutomationProperties_SetName(card, $"Notification from {item.AppName}: {item.Title}");

        // × in the top-left corner, on hover (like macOS).
        var close = new Button
        {
            Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9 },
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-9, -9, 0, 0),
            Visibility = Visibility.Hidden,
            Focusable = false,
            ToolTip = "Dismiss",
        };
        close.SetResourceReference(StyleProperty, "IconButton");
        close.SetResourceReference(BackgroundProperty, "PanelFallbackBrush");
        var host = new Grid();
        host.Children.Add(card);
        host.Children.Add(close);
        host.MouseEnter += (_, _) => close.Visibility = Visibility.Visible;
        host.MouseLeave += (_, _) => close.Visibility = Visibility.Hidden;
        close.Click += (_, e) =>
        {
            e.Handled = true;
            Dismiss(host);
        };
        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Dismiss(host);
            NotificationService.OpenApp(item);
            App.Notifications?.Remove(item);
        };
        return host;
    }

    private static TextBlock Text(string text, double size, bool secondary = false)
    {
        var block = new TextBlock { Text = text, FontSize = size };
        block.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "SecondaryTextBrush" : "TextBrush");
        return block;
    }

    private static void AutomationProperties_SetName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}
