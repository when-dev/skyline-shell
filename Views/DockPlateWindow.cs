using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SkylineShell.Interop;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Views;

/// <summary>
/// The dock's blurred background, shaped like the plate (any corner radius). Normally a composition backdrop
/// (<see cref="RoundedBackdrop"/>) clipped to the rounded rectangle; DWM acrylic ignores window regions on current
/// Windows 11 builds, so its blur showed square corners. Where composition is unavailable it falls back to DWM acrylic
/// plus a window region. The dock window above draws an anti-aliased rim over the edge. Only used while blur is on.
/// </summary>
internal sealed class DockPlateWindow : Window
{
    private IntPtr _hwnd;
    private RECT _rect;
    private int _radius = -1;
    private RoundedBackdrop? _backdrop;

    public DockPlateWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        Title = "Skyline Shell Dock Background";
        Width = 1;
        Height = 1;
    }

    public IntPtr Handle => _hwnd;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.SetToolWindow(_hwnd, noActivate: true);
        WindowEffects.PrepareTransparentSurface(_hwnd);
        WindowEffects.SetRoundedCorners(_hwnd, false);
        HwndSource.FromHwnd(_hwnd)!.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        });
        _backdrop = RoundedBackdrop.TryCreate(_hwnd);
        ApplyTint();
    }

    public void ApplyTint()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_backdrop != null) _backdrop.SetTint(App.Theme.DockTint);
        else if (!WindowEffects.SetAcrylic(_hwnd, App.Theme.DockTint)) WindowEffects.DisableAcrylic(_hwnd);
    }

    /// <summary>Places the plate at a physical-pixel rect with a rounded region of <paramref name="radius"/> px.</summary>
    public void Place(RECT rect, int radius, IntPtr insertAfter)
    {
        bool sized = rect.Width != _rect.Width || rect.Height != _rect.Height || radius != _radius;
        _rect = rect;
        // Never change the z-order here: a dock menu or preview opened above the dock must stay above it.
        SetWindowPos(_hwnd, insertAfter, rect.Left, rect.Top, Math.Max(1, rect.Width), Math.Max(1, rect.Height),
            SWP_NOACTIVATE | (insertAfter == IntPtr.Zero ? SWP_NOZORDER : 0));
        if (!sized) return;
        _radius = radius;
        if (_backdrop != null)
        {
            _backdrop.Update(rect.Width, rect.Height, radius);
            return;
        }
        // The region is owned by the window after SetWindowRgn.
        IntPtr region = CreateRoundRectRgn(0, 0, rect.Width + 1, rect.Height + 1, radius * 2, radius * 2);
        SetWindowRgn(_hwnd, region, true);
    }

    /// <summary>Moves without resizing (auto-hide slide).</summary>
    public void MoveTo(int left, int top) =>
        SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}
