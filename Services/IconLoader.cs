using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkylineShell.Services;

/// <summary>
/// Loads shell icons and display names on one background STA thread, so a new app (an Explorer window, a first launch)
/// never blocks the dock: IShellItemImageFactory and the property store can take hundreds of milliseconds, or longer
/// while explorer is busy. Results come back on the UI dispatcher; requests for the same key are coalesced.
/// </summary>
internal static class IconLoader
{
    private static readonly BlockingCollection<Action> Queue = new();
    private static readonly ConcurrentDictionary<string, List<Action<object?>>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static Thread? _thread;

    /// <summary>Runs <paramref name="load"/> in the background and hands its result to <paramref name="done"/> on the UI thread.</summary>
    public static void Load<T>(string key, Func<T?> load, Action<T?> done) where T : class
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        bool first = false;
        var waiters = Pending.GetOrAdd(key, _ =>
        {
            first = true;
            return [];
        });
        lock (waiters) waiters.Add(result => done(result as T));
        if (!first) return;
        EnsureThread();
        Queue.Add(() =>
        {
            T? result = null;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                result = load();
            }
            catch (Exception ex)
            {
                Log.Error($"Loading '{key}' failed", ex);
            }
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms > 50) Log.Trace($"Icons: '{key}' took {ms:0} ms (background)");
            dispatcher.BeginInvoke(() =>
            {
                if (!Pending.TryRemove(key, out var callbacks)) return;
                lock (callbacks)
                    foreach (var callback in callbacks) callback(result);
            }, DispatcherPriority.Background);
        });
    }

    private static void EnsureThread()
    {
        if (_thread != null) return;
        lock (Queue)
        {
            if (_thread != null) return;
            _thread = new Thread(() =>
            {
                foreach (var work in Queue.GetConsumingEnumerable()) work();
            })
            {
                IsBackground = true,
                Name = "Skyline Shell icons",
                Priority = ThreadPriority.BelowNormal,
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    /// <summary>A frozen image is safe to hand across threads; anything else is dropped.</summary>
    public static ImageSource? Frozen(ImageSource? image) => image is { IsFrozen: true } ? image : null;
}
