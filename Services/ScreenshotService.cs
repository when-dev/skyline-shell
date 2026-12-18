using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SkylineShell.Interop;
using SkylineShell.Views;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

public enum ScreenshotMode
{
    Selection,
    Window,
    FullScreen,
}

/// <summary>
/// The Control Center's Screenshot tile. Skyline Shell's own capture (no Snipping Tool): the monitor under the pointer is copied
/// with GDI (physical pixels, so it is exact at any DPI), then
/// <list type="bullet">
/// <item>Full screen: saved as it is;</item>
/// <item>Selection: a frozen, dimmed copy of the screen is shown; drag a rectangle (right-click or Esc cancels);</item>
/// <item>Window: the same overlay highlights the window under the pointer (as it was at capture time); click it.</item>
/// </list>
/// The image is saved as PNG in Pictures\Screenshots, copied to the clipboard, and a short "Saved" toast appears. An
/// optional timer (3, 5 or 10 s) waits before the screen is copied.
/// </summary>
internal static class ScreenshotService
{
    public static bool Busy { get; private set; }

    public static async Task TakeAsync(ScreenshotMode mode, int delaySeconds)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            PanelHost.Instance.Close();
            await Task.Delay(250); // the Control Center fades out first
            for (int left = delaySeconds; left > 0; left--)
            {
                Toast.Show($"Screenshot in {left}…", 1100);
                await Task.Delay(1000);
            }
            Toast.Hide();
            await Task.Delay(120);

            GetCursorPos(out var cursor);
            var monitor = MonitorHelper.FromPoint(cursor.X, cursor.Y) ?? MonitorHelper.GetMonitors()[0];
            var bounds = monitor.Bounds;
            var windows = mode == ScreenshotMode.Window ? VisibleWindows(bounds) : [];
            var screen = Capture(bounds);
            if (screen is null)
            {
                Toast.Show("Screenshot failed", 2000);
                return;
            }

            Int32Rect? area = mode == ScreenshotMode.FullScreen
                ? new Int32Rect(0, 0, screen.PixelWidth, screen.PixelHeight)
                : await ScreenshotOverlay.PickAsync(screen, monitor, mode, windows);
            if (area is not { Width: > 1, Height: > 1 } rect)
            {
                Log.Info("Screenshot cancelled");
                return;
            }
            var image = new CroppedBitmap(screen, rect);
            image.Freeze();
            string path = Save(image);
            try
            {
                Clipboard.SetImage(image);
            }
            catch (Exception ex)
            {
                Log.Error("Copying the screenshot to the clipboard failed", ex);
            }
            Log.Info($"Screenshot ({mode}, {rect.Width}x{rect.Height}) saved to {path}");
            Toast.Show($"Saved · {Path.GetFileName(path)}", 2200);
        }
        catch (Exception ex)
        {
            Log.Error("Screenshot failed", ex);
            Toast.Show("Screenshot failed", 2000);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Pictures\Screenshots (the Windows known folder), created if needed; returns the file written.</summary>
    internal static string Save(BitmapSource image)
    {
        string folder = KnownFolder(new Guid("b7bede81-df94-4682-a7d8-57a52620b86f"))
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss} ({i}).png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    /// <summary>Copies a screen rectangle (physical pixels) with GDI, including layered windows.</summary>
    internal static BitmapSource? Capture(RECT bounds)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        IntPtr screenDc = GetDC(IntPtr.Zero), memoryDc = CreateCompatibleDC(screenDc), bitmap = CreateCompatibleBitmap(screenDc, width, height);
        try
        {
            IntPtr old = SelectObject(memoryDc, bitmap);
            BitBlt(memoryDc, 0, 0, width, height, screenDc, bounds.Left, bounds.Top, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */);
            SelectObject(memoryDc, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex)
        {
            Log.Error("Screen capture failed", ex);
            return null;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>Visible app windows on the monitor, top-most first, as rectangles relative to the monitor (DWM frame bounds).</summary>
    private static List<Int32Rect> VisibleWindows(RECT monitor)
    {
        var result = new List<Int32Rect>();
        uint own = (uint)Environment.ProcessId;
        var buffer = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == own && hwnd != App.PreferencesHandle) return true;
            buffer.Clear();
            GetClassName(hwnd, buffer, buffer.Capacity);
            if (buffer.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return true;
            if (DwmGetFrame(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT frame, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out frame))
                return true;
            int left = Math.Max(frame.Left, monitor.Left), top = Math.Max(frame.Top, monitor.Top);
            int right = Math.Min(frame.Right, monitor.Right), bottom = Math.Min(frame.Bottom, monitor.Bottom);
            if (right - left < 40 || bottom - top < 30) return true;
            result.Add(new Int32Rect(left - monitor.Left, top - monitor.Top, right - left, bottom - top));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr path) != 0) return null;
        try
        {
            return Marshal.PtrToStringUni(path);
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetFrame(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
