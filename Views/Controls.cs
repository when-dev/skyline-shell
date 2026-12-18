using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace SkylineShell.Views;

/// <summary>Menu bar button that stays highlighted while its panel is open.</summary>
public sealed class BarItem : Button
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(BarItem), new PropertyMetadata(false));

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }
}

/// <summary>
/// Slider whose knob and fill are positioned here, not by WPF's Track: the knob's centre travels from KnobSize/2 to
/// width - KnobSize/2, the fill ends exactly at the knob's centre, and both are snapped to device pixels, so the knob,
/// the fill, the value and its label always agree (at any DPI). The pointer moves the knob from the first click
/// anywhere on the track; the wheel and the keyboard (arrows, Page Up/Down, Home/End) change the value too.
/// <see cref="Floor"/> is the lowest selectable value on a track that still starts at Minimum (Opacity: a 0 to 100 %
/// track whose knob stops at 30 %, so 30 % sits at 30 % of the track).
/// </summary>
public sealed class MacSlider : Slider
{
    public static readonly DependencyProperty KnobSizeProperty =
        DependencyProperty.Register(nameof(KnobSize), typeof(double), typeof(MacSlider), new FrameworkPropertyMetadata(22.0, (d, _) => ((MacSlider)d).UpdateGeometry()));

    public static readonly DependencyProperty FloorProperty =
        DependencyProperty.Register(nameof(Floor), typeof(double), typeof(MacSlider), new FrameworkPropertyMetadata(double.NaN, (d, _) => d.CoerceValue(ValueProperty)));

    private static readonly DependencyPropertyKey KnobOffsetKey =
        DependencyProperty.RegisterReadOnly(nameof(KnobOffset), typeof(double), typeof(MacSlider), new PropertyMetadata(0.0));
    public static readonly DependencyProperty KnobOffsetProperty = KnobOffsetKey.DependencyProperty;

    private static readonly DependencyPropertyKey FillWidthKey =
        DependencyProperty.RegisterReadOnly(nameof(FillWidth), typeof(double), typeof(MacSlider), new PropertyMetadata(0.0));
    public static readonly DependencyProperty FillWidthProperty = FillWidthKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsDraggingKey =
        DependencyProperty.RegisterReadOnly(nameof(IsDragging), typeof(bool), typeof(MacSlider), new PropertyMetadata(false));
    public static readonly DependencyProperty IsDraggingProperty = IsDraggingKey.DependencyProperty;

    private static readonly DependencyPropertyKey ShowFocusRingKey =
        DependencyProperty.RegisterReadOnly(nameof(ShowFocusRing), typeof(bool), typeof(MacSlider), new PropertyMetadata(false));
    public static readonly DependencyProperty ShowFocusRingProperty = ShowFocusRingKey.DependencyProperty;

    static MacSlider()
    {
        ValueProperty.OverrideMetadata(typeof(MacSlider), new FrameworkPropertyMetadata(0.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.Journal, null, CoerceToRange));
    }

    /// <summary>Diameter of the knob (its centre travels between the two ends of the track).</summary>
    public double KnobSize
    {
        get => (double)GetValue(KnobSizeProperty);
        set => SetValue(KnobSizeProperty, value);
    }

    /// <summary>Lowest selectable value (NaN: Minimum).</summary>
    public double Floor
    {
        get => (double)GetValue(FloorProperty);
        set => SetValue(FloorProperty, value);
    }

    /// <summary>Left edge of the knob in DIPs, snapped to device pixels.</summary>
    public double KnobOffset => (double)GetValue(KnobOffsetProperty);

    /// <summary>Width of the filled part: from the start of the track to the knob's centre.</summary>
    public double FillWidth => (double)GetValue(FillWidthProperty);

    public bool IsDragging => (bool)GetValue(IsDraggingProperty);

    /// <summary>True while focused from the keyboard (Tab), not after a click.</summary>
    public bool ShowFocusRing => (bool)GetValue(ShowFocusRingProperty);

    private static object CoerceToRange(DependencyObject d, object value)
    {
        var slider = (MacSlider)d;
        double v = (double)value;
        double low = double.IsNaN(slider.Floor) ? slider.Minimum : Math.Max(slider.Minimum, slider.Floor);
        return double.IsNaN(v) ? low : Math.Clamp(v, low, Math.Max(low, slider.Maximum));
    }

    protected override void OnMinimumChanged(double oldMinimum, double newMinimum)
    {
        base.OnMinimumChanged(oldMinimum, newMinimum);
        UpdateGeometry();
    }

    protected override void OnMaximumChanged(double oldMaximum, double newMaximum)
    {
        base.OnMaximumChanged(oldMaximum, newMaximum);
        UpdateGeometry();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        UpdateGeometry();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        UpdateGeometry();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateGeometry();
    }

    private void UpdateGeometry()
    {
        double knob = KnobSize, travel = Math.Max(0, ActualWidth - knob), range = Maximum - Minimum;
        double ratio = range > 0 ? Math.Clamp((Value - Minimum) / range, 0, 1) : 0;
        double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        double offset = Math.Round(ratio * travel * dpi) / dpi;
        SetValue(KnobOffsetKey, offset);
        SetValue(FillWidthKey, offset + knob / 2);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Focusable) Focus();
        SetValue(ShowFocusRingKey, false);
        CaptureMouse();
        SetValue(IsDraggingKey, true);
        SetFromPointer(e);
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) SetFromPointer(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        SetValue(IsDraggingKey, false);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        SetValue(ShowFocusRingKey, InputManager.Current.MostRecentInputDevice is KeyboardDevice);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        SetValue(ShowFocusRingKey, false);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double step = Step * (Maximum - Minimum > 40 ? 2 : 1);
        Value = Snap(Value + Math.Sign(e.Delta) * step);
        e.Handled = true;
    }

    /// <summary>Wheel step: SmallChange (1 unless a style sets it).</summary>
    private double Step => SmallChange > 0 ? SmallChange : 1;

    private double Snap(double value) => Math.Round(value / Step) * Step;

    private void SetFromPointer(MouseEventArgs e)
    {
        // The knob's centre follows the pointer: map the centre's travel range onto the value range.
        double knob = KnobSize;
        double usable = Math.Max(1, ActualWidth - knob);
        double ratio = Math.Clamp((e.GetPosition(this).X - knob / 2) / usable, 0, 1);
        Value = Snap(Minimum + ratio * (Maximum - Minimum));
    }
}

/// <summary>Collapses for null or empty strings (ConverterParameter=invert: visible only when empty).</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        bool empty = value is null || value is string { Length: 0 };
        if (parameter as string == "invert") empty = !empty;
        return empty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Icon file (.ico/.exe/.png/…) → image, cached.</summary>
public sealed class IconPathConverter : IValueConverter
{
    private static readonly Dictionary<string, System.Windows.Media.ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string { Length: > 0 } path) return null;
        path = Environment.ExpandEnvironmentVariables(path.Trim('"'));
        if (!Cache.TryGetValue(path, out var image))
        {
            image = SkylineShell.Interop.ShellIcons.Get(path, 32);
            Cache[path] = image;
        }
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Centres a text's digits and capitals in the menu bar. A TextBlock is centred by its line box, which also holds room
/// for descenders, so "90%" or "10:00 PM" sat about 1.5 px below the icons. This moves the text by the difference
/// between the line box centre and the cap-height centre, taken from the font itself and rounded to whole device
/// pixels so the text stays crisp.
/// </summary>
public static class CapCentered
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(CapCentered), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text || e.NewValue is not true) return;
        text.Loaded += (_, _) =>
        {
            Apply(text);
            if (Window.GetWindow(text) is { } window) window.DpiChanged += (_, _) => Apply(text);
        };
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.FontFamilyProperty, typeof(TextBlock)).AddValueChanged(text, (_, _) => Apply(text));
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.FontSizeProperty, typeof(TextBlock)).AddValueChanged(text, (_, _) => Apply(text));
    }

    private static void Apply(TextBlock text)
    {
        var family = text.FontFamily;
        var typeface = new System.Windows.Media.Typeface(family, text.FontStyle, text.FontWeight, text.FontStretch);
        if (!typeface.TryGetGlyphTypeface(out var glyphs)) return;
        double size = text.FontSize;
        double lineCentre = family.LineSpacing * size / 2;
        double capCentre = family.Baseline * size - glyphs.CapsHeight * size / 2;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(text).DpiScaleY;
        double shift = Math.Round((lineCentre - capCentre) * scale) / scale;
        text.RenderTransform = shift == 0 ? System.Windows.Media.Transform.Identity : new System.Windows.Media.TranslateTransform(0, shift);
    }
}
