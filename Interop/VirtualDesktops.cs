using System.Runtime.InteropServices;

namespace SkylineShell.Interop;

/// <summary>The documented IVirtualDesktopManager: which virtual desktop a window is on.</summary>
internal static class VirtualDesktops
{
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out int onCurrent);
        [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid desktopId);
    }

    private static IVirtualDesktopManager? _manager;
    private static bool _unavailable;

    private static IVirtualDesktopManager? Manager
    {
        get
        {
            if (_manager != null || _unavailable) return _manager;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"));
                _manager = type is null ? null : Activator.CreateInstance(type) as IVirtualDesktopManager;
            }
            catch (Exception ex)
            {
                Services.Log.Error("Virtual desktop manager unavailable", ex);
            }
            _unavailable = _manager is null;
            return _manager;
        }
    }

    /// <summary>True only when the window belongs to a virtual desktop that is not the current one.</summary>
    public static bool IsOnOtherDesktop(IntPtr hwnd)
    {
        var manager = Manager;
        if (manager is null) return false;
        try
        {
            if (manager.GetWindowDesktopId(hwnd, out var id) != 0 || id == Guid.Empty) return false;
            return manager.IsWindowOnCurrentVirtualDesktop(hwnd, out int onCurrent) == 0 && onCurrent == 0;
        }
        catch
        {
            return false;
        }
    }
}
