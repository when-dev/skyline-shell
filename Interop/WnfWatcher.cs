using System.Runtime.InteropServices;

namespace SkylineShell.Interop;

/// <summary>
/// Calls back when a Windows Notification Facility (WNF) state changes. The shell bumps the state
/// <see cref="ShellNotifications"/> whenever a notification is added to or removed from the notification centre, which
/// is how Skyline Shell, a plain desktop app that Windows does not send NotificationChanged to, learns about new notifications
/// without reading the whole centre over and over. RtlSubscribeWnfStateChangeNotification is undocumented but has been
/// stable since Windows 8; if it is unavailable, <see cref="Subscribe"/> returns null and the caller checks
/// <see cref="ChangeStamp"/> instead (one system call).
/// </summary>
internal sealed class WnfWatcher : IDisposable
{
    /// <summary>WNF_SHEL_NOTIFICATIONS: +1 for every notification added to (or removed from) the centre.</summary>
    public const ulong ShellNotifications = 0x0D83063EA3BC1035;

    private delegate int WnfCallback(ulong stateName, uint changeStamp, IntPtr typeId, IntPtr context, IntPtr buffer, uint bufferSize);

    private readonly WnfCallback _callback; // kept alive for as long as the subscription
    private IntPtr _subscription;

    private WnfWatcher(Action changed)
    {
        _callback = (_, _, _, _, _, _) =>
        {
            try
            {
                changed();
            }
            catch
            {
                // never let an exception reach the native thread pool
            }
            return 0;
        };
    }

    /// <summary>Subscribes; <paramref name="changed"/> runs on a thread-pool thread. Null when WNF is unavailable.</summary>
    public static WnfWatcher? Subscribe(ulong state, Action changed)
    {
        try
        {
            var watcher = new WnfWatcher(changed);
            int status = RtlSubscribeWnfStateChangeNotification(out watcher._subscription, state, ChangeStamp(state), watcher._callback,
                IntPtr.Zero, IntPtr.Zero, 0, 0);
            return status == 0 && watcher._subscription != IntPtr.Zero ? watcher : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The state's change counter (0 when it cannot be read).</summary>
    public static uint ChangeStamp(ulong state)
    {
        uint size = 0;
        return NtQueryWnfStateData(ref state, IntPtr.Zero, IntPtr.Zero, out uint stamp, [], ref size) is 0 or unchecked((int)0xC0000023) ? stamp : 0;
    }

    public void Dispose()
    {
        if (_subscription == IntPtr.Zero) return;
        RtlUnsubscribeWnfStateChangeNotification(_subscription);
        _subscription = IntPtr.Zero;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlSubscribeWnfStateChangeNotification(out IntPtr subscription, ulong stateName, uint changeStamp,
        WnfCallback callback, IntPtr callbackContext, IntPtr typeId, uint serializationGroup, uint unknown);

    [DllImport("ntdll.dll")]
    private static extern int RtlUnsubscribeWnfStateChangeNotification(IntPtr subscription);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryWnfStateData(ref ulong stateName, IntPtr typeId, IntPtr scope, out uint changeStamp, byte[] buffer, ref uint size);
}
