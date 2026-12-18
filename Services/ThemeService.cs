using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// Chooses the Dark/Light palette and computes the bar/panel tint from settings
/// (colour, opacity, blur) and the Windows theme / transparency setting.
/// </summary>
internal sealed class ThemeService
{
    public static readonly Color DefaultDark = Color.FromRgb(0x2E, 0x2E, 0x30);
    public static readonly Color DefaultLight = Color.FromRgb(0xF2, 0xF2, 0xF5);

    private readonly ResourceDictionary _dark = new() { Source = new Uri("pack://application:,,,/Themes/Dark.xaml") };
    private ResourceDictionary? _light;
    private string _signature = "";

    public bool IsDark { get; private set; } = true;

    /// <summary>Windows "Transparency effects". When off, DWM renders acrylic as an opaque tint.</summary>
    public bool TransparencyEnabled { get; private set; } = true;

    /// <summary>Acrylic is used only when both the setting and Windows allow it; otherwise a translucent solid.</summary>
    public bool UseBlur { get; private set; } = true;

    public Color BaseColor { get; private set; } = DefaultDark;
    public Color BarTint { get; private set; }
    public Color PanelTint { get; private set; }
    public Color PanelBorder { get; private set; }

    /// <summary>Dock tint and blur: the bar's unless the dock overrides them.</summary>
    public Color DockTint { get; private set; }
    public bool DockUseBlur { get; private set; } = true;
    public Color DockBorder { get; private set; }

    public event Action? ThemeChanged;

    public void Apply(AppSettings settings)
    {
        // Bar and dock theme: Follow Windows ("System", live via ImmersiveColorSet), Light, Dark, Windows Terminal's
        // background, or a Custom colour. Only "System" depends on the Windows theme.
        Color? custom = settings.Theme switch
        {
            "Custom" => TryParseColor(settings.BackgroundColor),
            "Terminal" => TryParseColor(TerminalTheme.ReadDefaultBackground().Color),
            _ => null,
        };
        bool dark = custom is Color c ? Luminance(c) < 0.5 : settings.Theme switch
        {
            "Dark" => true,
            "Light" => false,
            _ => SystemUsesDarkTheme(),
        };
        bool transparency = ReadPersonalize("EnableTransparency", 1) != 0;
        bool blur = transparency && settings.Blur;
        Color baseColor = custom ?? (dark ? DefaultDark : DefaultLight);
        double opacity = Math.Clamp(settings.BackgroundOpacity, 0, 1.0);

        Color dockBase = TryParseColor(settings.DockBackgroundColor) ?? baseColor;
        double dockOpacity = Math.Clamp(settings.DockOpacity ?? opacity, 0, 1.0);
        bool dockBlur = transparency && (settings.DockBlur ?? settings.Blur);
        string signature = $"{dark}|{blur}|{baseColor}|{opacity:0.000}|{dockBase}|{dockOpacity:0.000}|{dockBlur}";
        if (signature == _signature) return;
        _signature = signature;

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var palette = dark ? _dark : (_light ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Light.xaml") });
        if (dictionaries.Count > 0) dictionaries[0] = palette;
        else dictionaries.Add(palette);

        IsDark = dark;
        TransparencyEnabled = transparency;
        UseBlur = blur;
        BaseColor = baseColor;
        BarTint = WithAlpha(baseColor, opacity);
        // Panels share the tint; without blur they need more body to stay readable over busy content.
        PanelTint = WithAlpha(baseColor, blur ? Math.Max(opacity, 0.88) : Math.Max(opacity, 0.98));
        PanelBorder = Mix(baseColor, dark ? Colors.White : Colors.Black, dark ? 0.16 : 0.18);
        DockTint = WithAlpha(dockBase, dockOpacity);
        DockUseBlur = dockBlur;
        DockBorder = WithAlpha(Mix(dockBase, Luminance(dockBase) < 0.5 ? Colors.White : Colors.Black, 0.25), 0.55);

        // Brushes used when blur is off (and as the WPF-side fallback if acrylic is refused).
        var resources = Application.Current.Resources;
        resources["BarFallbackBrush"] = Frozen(BarTint);
        resources["PanelFallbackBrush"] = Frozen(PanelTint);
        resources["WindowFallbackBrush"] = Frozen(WithAlpha(baseColor, 0.985));
        resources["TintSolidBrush"] = Frozen(baseColor);
        resources["DockFallbackBrush"] = Frozen(DockTint);
        resources["DockBorderBrush"] = Frozen(DockBorder);
        ThemeChanged?.Invoke();
    }

    public static Color? TryParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string hex = text.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(ch => new string(ch, 2)));
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    // Never fully transparent: an alpha-0 pixel of a layered window lets clicks fall through to the window behind,
    // so 0 % opacity keeps an invisible 1/255 tint and the bar and dock stay clickable.
    private static Color WithAlpha(Color c, double alpha) => Color.FromArgb((byte)Math.Max(1, Math.Round(alpha * 255)), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static SolidColorBrush Frozen(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static bool SystemUsesDarkTheme() => ReadPersonalize("AppsUseLightTheme", 0) == 0;

    private static int ReadPersonalize(string name, int fallback)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue(name) is int value ? value : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
