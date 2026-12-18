using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Interop;

internal sealed record MonitorInfo(IntPtr Handle, string DeviceName, RECT Bounds, RECT WorkArea, bool IsPrimary, uint Dpi)
{
    public double Scale => Dpi / 96.0;
}

internal static class MonitorHelper
{
    public static List<MonitorInfo> GetMonitors()
    {
        var result = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            if (FromHandle(h) is { } info) result.Add(info);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static MonitorInfo? FromPoint(int x, int y) =>
        FromHandle(MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST));

    private static MonitorInfo? FromHandle(IntPtr hMonitor)
    {
        var mi = new MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(hMonitor, ref mi)) return null;
        uint dpi = 96;
        if (GetDpiForMonitor(hMonitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out _) == 0 && dx > 0) dpi = dx;
        return new MonitorInfo(hMonitor, mi.szDevice, mi.rcMonitor, mi.rcWork, (mi.dwFlags & MONITORINFOF_PRIMARY) != 0, dpi);
    }
}
