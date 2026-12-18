using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace SkylineShell.Interop;

/// <summary>
/// A blurred, tinted backdrop with any corner radius, drawn with Windows.UI.Composition on top of a window. DWM's own
/// acrylic (SetWindowCompositionAttribute) ignores window regions on current Windows 11 builds and only rounds corners
/// by its fixed ~8 px, so a rounded dock plate showed square blurred corners. Here the window only exposes the desktop
/// behind it (ACCENT_ENABLE_HOSTBACKDROP), and a host backdrop brush plus a tint layer are clipped to a rounded
/// rectangle. <see cref="TryCreate"/> returns null where that is unavailable, and the caller keeps DWM acrylic.
/// </summary>
internal sealed class RoundedBackdrop
{
    private static object? _queueController; // one DispatcherQueue per UI thread, kept for the app's lifetime
    private static Compositor? _compositor;

    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root;
    private readonly SpriteVisual _blur;
    private readonly SpriteVisual _tint;
    private readonly CompositionRoundedRectangleGeometry _shape;

    private RoundedBackdrop(Compositor compositor, DesktopWindowTarget target)
    {
        _target = target;
        _root = compositor.CreateContainerVisual();
        _blur = compositor.CreateSpriteVisual();
        _blur.Brush = compositor.CreateHostBackdropBrush();
        _tint = compositor.CreateSpriteVisual();
        _root.Children.InsertAtTop(_blur);
        _root.Children.InsertAtTop(_tint);
        _shape = compositor.CreateRoundedRectangleGeometry();
        _root.Clip = compositor.CreateGeometricClip(_shape);
        _target.Root = _root;
    }

    public static RoundedBackdrop? TryCreate(IntPtr hwnd)
    {
        try
        {
            if (!WindowEffects.SetHostBackdrop(hwnd)) return null;
            _compositor ??= CreateCompositor();
            var target = CreateTarget(_compositor, hwnd);
            return target is null ? null : new RoundedBackdrop(_compositor, target);
        }
        catch (Exception ex)
        {
            Services.Log.Info($"Rounded backdrop unavailable ({ex.GetType().Name}: {ex.Message}); using DWM acrylic");
            return null;
        }
    }

    /// <summary>Size and corner radius in physical pixels (a desktop window target is laid out in pixels).</summary>
    public void Update(int width, int height, int radius)
    {
        var size = new Vector2(Math.Max(1, width), Math.Max(1, height));
        _root.Size = size;
        _blur.Size = size;
        _tint.Size = size;
        _shape.Size = size;
        _shape.CornerRadius = new Vector2(radius, radius);
    }

    public void SetTint(System.Windows.Media.Color tint)
    {
        _tint.Brush = _compositor!.CreateColorBrush(Windows.UI.Color.FromArgb(tint.A, tint.R, tint.G, tint.B));
    }

    public void SetVisible(bool visible) => _root.IsVisible = visible;

    private static Compositor CreateCompositor()
    {
        // Windows.UI.Composition needs a DispatcherQueue on this (the WPF UI) thread.
        var options = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2 /* current */, apartmentType = 2 /* STA */ };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out IntPtr controller));
        _queueController = controller;
        return new Compositor();
    }

    private static DesktopWindowTarget? CreateTarget(Compositor compositor, IntPtr hwnd)
    {
        IntPtr unknown = ((WinRT.IWinRTObject)compositor).NativeObject.ThisPtr;
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"); // ICompositorDesktopInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out IntPtr interop));
        try
        {
            // vtable: IUnknown (3 slots), then CreateDesktopWindowTarget(HWND, BOOL isTopmost, IDesktopWindowTarget**).
            IntPtr slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(interop), 3 * IntPtr.Size);
            var create = Marshal.GetDelegateForFunctionPointer<CreateDesktopWindowTargetFn>(slot);
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 1, out IntPtr target));
            try
            {
                return DesktopWindowTarget.FromAbi(target);
            }
            finally
            {
                Marshal.Release(target);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateDesktopWindowTargetFn(IntPtr self, IntPtr hwnd, int isTopmost, out IntPtr target);

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
}
