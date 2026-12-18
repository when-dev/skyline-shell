using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// Borderless acrylic popup used for every dropdown. Windows 11 DWM supplies the rounded
/// corners, 1 px border and soft shadow; content fades and slides in over 150 ms.
/// </summary>
internal sealed class PanelWindow : Window
{
    private static readonly Duration InDuration = new(TimeSpan.FromMilliseconds(150));
    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };

    private readonly Border _root;
    private readonly TranslateTransform _slide = new();
    private IntPtr _hwnd;

    public PanelWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        Title = "Skyline Shell";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "UiFont");
        FontSize = 13;

        _root = new Border { RenderTransform = _slide };
        Content = _root;

        Activated += (_, _) => Services.Log.Trace("Panel activated");
        Deactivated += (_, _) =>
        {
            Services.Log.Trace($"Panel deactivated (visible={IsVisible})");
            if (DismissOnDeactivate && IsVisible) Dismissed?.Invoke();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !TrayInput.Dragging) // during a drag Esc only cancels the drag
            {
                e.Handled = true;
                Dismissed?.Invoke();
            }
        };
        App.Theme.ThemeChanged += ApplyTheme;
        Closed += (_, _) => App.Theme.ThemeChanged -= ApplyTheme;
    }

    /// <summary>Raised on Esc or focus loss; the host decides how to close.</summary>
    public event Action? Dismissed;

    public bool DismissOnDeactivate { get; set; } = true;

    public FrameworkElement? PanelContent => _root.Child as FrameworkElement;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(_hwnd, noActivate: false);
        WindowEffects.PrepareTransparentSurface(_hwnd);
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool rounded = WindowEffects.SetRoundedCorners(_hwnd, true, App.Theme.PanelBorder);
        WindowEffects.SetDarkFrame(_hwnd, App.Theme.IsDark);
        bool acrylic = App.Theme.UseBlur && WindowEffects.SetAcrylic(_hwnd, App.Theme.PanelTint);
        if (!acrylic) WindowEffects.DisableAcrylic(_hwnd);
        if (acrylic) _root.Background = Brushes.Transparent;
        else _root.SetResourceReference(Border.BackgroundProperty, "PanelFallbackBrush");
        if (!rounded)
        {
            // Pre-Windows 11: draw our own 1 px border (corners stay square without DWM rounding).
            _root.BorderThickness = new Thickness(1);
            _root.SetResourceReference(Border.BorderBrushProperty, "PanelInnerBorderBrush");
        }
    }

    public void SetPanelContent(FrameworkElement? content) => _root.Child = content;

    /// <summary>Desired panel size in DIPs.</summary>
    public Size MeasurePanel()
    {
        _root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _root.DesiredSize;
    }

    /// <summary>Shows the panel with its top-left corner at physical pixel (x, y).</summary>
    public void ShowAt(int x, int y, double scale)
    {
        Left = x / scale;
        Top = y / scale;
        if (!IsVisible) Show();
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        Activate();

        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, InDuration) { EasingFunction = Ease });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, InDuration) { EasingFunction = Ease });
    }
}
