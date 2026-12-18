using System.Runtime;
using System.Windows.Threading;
using SkylineShell.Interop;

namespace SkylineShell.Services;

/// <summary>
/// Compacts the managed heap and returns unused pages to the OS a few seconds after
/// the UI goes idle (startup finished, panel closed). Pages fault back in on demand.
/// </summary>
internal static class MemoryTrimmer
{
    private static DispatcherTimer? _timer;

    public static void Schedule(int delayMs = 3000)
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            _timer.Tick += (_, _) =>
            {
                _timer!.Stop();
                TrimNow();
            };
        }
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _timer.Start();
    }

    public static void TrimNow()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1);
        }
        catch (Exception ex)
        {
            Log.Error("Trimming memory failed", ex);
        }
    }
}
