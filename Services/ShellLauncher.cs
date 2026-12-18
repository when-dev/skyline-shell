using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SkylineShell.Services;

/// <summary>
/// Starts programs through the desktop's Explorer (IShellDispatch2.ShellExecute on the desktop folder view), so they run
/// with Explorer's normal rights even when Skyline Shell runs as administrator. Without elevation it is a plain ShellExecute.
/// SKYLINESHELL_SHELL_LAUNCH=1 forces the Explorer path (to test it without elevation).
/// </summary>
internal static class ShellLauncher
{
    private static readonly bool Forced = Environment.GetEnvironmentVariable("SKYLINESHELL_SHELL_LAUNCH") == "1";

    /// <summary>True when launches must go through Explorer (Skyline Shell is elevated, or the test switch is set).</summary>
    public static bool ThroughExplorer => WindowActions.IsSelfElevated || Forced;

    public static void Open(string target, string? arguments)
    {
        if (ThroughExplorer)
        {
            try
            {
                OpenThroughExplorer(target, arguments);
                Log.Trace($"Launched through Explorer (not elevated): {target} {arguments}");
                return;
            }
            catch (Exception ex) when (WindowActions.IsSelfElevated)
            {
                // Fail closed: a direct start would give the app Skyline Shell's administrator rights.
                Log.Error($"Launching '{target}' through Explorer failed; not starting it with administrator rights", ex);
                Views.Toast.Show($"Couldn't open {Path.GetFileNameWithoutExtension(target)} without administrator rights.", 4000);
                return;
            }
            catch (Exception ex)
            {
                Log.Error($"Launching '{target}' through Explorer failed; starting it directly", ex); // test switch only
            }
        }
        var info = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(arguments)) info.Arguments = arguments;
        Process.Start(info)?.Dispose();
    }

    private static void OpenThroughExplorer(string target, string? arguments)
    {
        // Skyline Shell holds the foreground right (the user just clicked it); pass it on so the app Explorer starts can come
        // to the front.
        AllowSetForegroundWindow(-1 /* ASFW_ANY */);
        var shellWindows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
        object location = 0 /* CSIDL_DESKTOP */, root = Missing.Value;
        object desktop = shellWindows.FindWindowSW(ref location, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */);
        try
        {
            var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
            var iid = typeof(IShellBrowser).GUID;
            Marshal.ThrowExceptionForHR(((IServiceProvider)desktop).QueryService(ref sid, ref iid, out object browserObject));
            var browser = (IShellBrowser)browserObject;
            Marshal.ThrowExceptionForHR(browser.QueryActiveShellView(out var view));
            var dispatch = new Guid("00020400-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref dispatch, out object folderView));
            object application = folderView.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, folderView, null)!;
            application.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, application,
                [Environment.ExpandEnvironmentVariables(target), arguments ?? "", "", "open", 1]);
        }
        finally
        {
            Marshal.ReleaseComObject(desktop);
            Marshal.ReleaseComObject(shellWindows);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        int Register([MarshalAs(UnmanagedType.IDispatch)] object disp, int hwnd, int swClass);
        int RegisterPending(int threadId, [MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int swClass);
        void Revoke(int cookie);
        void OnNavigate(int cookie, [MarshalAs(UnmanagedType.Struct)] ref object loc);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int swClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void _GetWindow();
        void _ContextSensitiveHelp();
        void _InsertMenusSB();
        void _SetMenuSB();
        void _RemoveMenusSB();
        void _SetStatusTextSB();
        void _EnableModelessSB();
        void _TranslateAcceleratorSB();
        void _BrowseObject();
        void _GetViewStateStream();
        void _GetControlWindow();
        void _SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out IShellView view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void _GetWindow();
        void _ContextSensitiveHelp();
        void _TranslateAccelerator();
        void _EnableModeless();
        void _UIActivate();
        void _Refresh();
        void _CreateViewWindow();
        void _DestroyViewWindow();
        void _GetCurrentInfo();
        void _AddPropertySheetPages();
        void _SaveViewState();
        void _SelectItem();
        [PreserveSig] int GetItemObject(uint item, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }
}
