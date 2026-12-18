using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Interop;

/// <summary>Acrylic backdrop, Windows 11 corner rounding and tool-window styling for WPF windows.</summary>
internal static class WindowEffects
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
    private const int ACCENT_ENABLE_HOSTBACKDROP = 5;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;

    public static bool IsWindows11 { get; } = Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Makes the WPF surface transparent so DWM effects show through.</summary>
    public static void PrepareTransparentSurface(IntPtr hwnd)
    {
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget != null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    /// <summary>Enables acrylic blur behind the window tinted with <paramref name="tint"/>. Returns false if unsupported.</summary>
    public static bool SetAcrylic(IntPtr hwnd, Color tint)
    {
        var accent = new AccentPolicy
        {
            AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
            // Acrylic with zero alpha is ignored by DWM on some builds.
            GradientColor = (uint)(Math.Max(tint.A, (byte)1) << 24 | tint.B << 16 | tint.G << 8 | tint.R),
        };
        return ApplyAccent(hwnd, accent);
    }

    /// <summary>
    /// Lets the window's own composition visuals sample the blurred desktop behind it (Compositor.CreateHostBackdropBrush)
    /// without DWM painting a rectangular backdrop itself. Used where the blur needs a shape DWM cannot clip to.
    /// </summary>
    public static bool SetHostBackdrop(IntPtr hwnd) => ApplyAccent(hwnd, new AccentPolicy { AccentState = ACCENT_ENABLE_HOSTBACKDROP });

    public static void DisableAcrylic(IntPtr hwnd) => ApplyAccent(hwnd, new AccentPolicy { AccentState = ACCENT_DISABLED });

    private static bool ApplyAccent(IntPtr hwnd, AccentPolicy accent)
    {
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>Windows 11 DWM rounding (with native soft shadow) and a 1 px border colour.</summary>
    public static bool SetRoundedCorners(IntPtr hwnd, bool round, Color? border = null)
    {
        if (!IsWindows11) return false;
        int pref = round ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
        bool ok = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)) == 0;
        if (border is Color c)
        {
            int colorRef = c.R | c.G << 8 | c.B << 16;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
        }
        return ok;
    }

    public static void SetDarkFrame(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>Hides the window from Alt+Tab and optionally prevents it from taking activation.</summary>
    public static void SetToolWindow(IntPtr hwnd, bool noActivate)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_TOOLWINDOW;
        if (noActivate) ex |= WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }
}
