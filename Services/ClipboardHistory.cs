using System.Runtime.InteropServices;
using System.Windows;

namespace SkylineShell.Services;

/// <summary>
/// The last 10 texts copied, for the Control Center's Clipboard tile. Text only, in memory only: nothing is ever written
/// to disk, and the list is gone when Skyline Shell quits or the master switch turns Skyline Shell off. Copies that password managers
/// mark as private (ExcludeClipboardContentFromMonitorProcessing, CanIncludeInClipboardHistory = 0) are skipped.
/// Event driven: AddClipboardFormatListener on Skyline Shell's message window (WM_CLIPBOARDUPDATE).
/// </summary>
internal static class ClipboardHistory
{
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int Capacity = 10;
    private static readonly List<string> Items = [];
    private static IntPtr _window;

    public static IReadOnlyList<string> Recent => Items;

    public static event Action? Changed;

    public static void Start(IntPtr messageWindow)
    {
        if (_window != IntPtr.Zero) return;
        _window = messageWindow;
        if (!AddClipboardFormatListener(messageWindow)) Log.Info("Clipboard history: AddClipboardFormatListener failed");
    }

    public static void Stop()
    {
        if (_window == IntPtr.Zero) return;
        RemoveClipboardFormatListener(_window);
        _window = IntPtr.Zero;
        Clear();
    }

    public static void Clear()
    {
        Items.Clear();
        Changed?.Invoke();
    }

    private static System.Windows.Threading.DispatcherTimer? _read;
    private static int _attempts;

    /// <summary>
    /// WM_CLIPBOARDUPDATE: read the text 100 ms later (the copying app may still hold the clipboard open), retrying up
    /// to 3 times, then remember it newest first, without duplicates.
    /// </summary>
    public static void OnClipboardUpdate()
    {
        _attempts = 0;
        _read ??= CreateReadTimer();
        _read.Stop();
        _read.Start();
    }

    private static System.Windows.Threading.DispatcherTimer CreateReadTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!TryRead() && ++_attempts < 3) timer.Start();
        };
        return timer;
    }

    /// <summary>False when the clipboard could not be opened (try again); true when done (remembered or skipped).</summary>
    private static bool TryRead()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || !data.GetDataPresent(DataFormats.UnicodeText)) return true;
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"))
            {
                Log.Trace("Clipboard history: private copy skipped");
                return true;
            }
            if (data.GetDataPresent("CanIncludeInClipboardHistory") && data.GetData("CanIncludeInClipboardHistory") is System.IO.MemoryStream flag
                && flag.Length >= 4 && flag.ToArray()[0] == 0)
            {
                Log.Trace("Clipboard history: copy marked as not for history, skipped");
                return true;
            }
            if (data.GetData(DataFormats.UnicodeText) is not string text || string.IsNullOrWhiteSpace(text)) return true;
            if (text.Length > 20000) text = text[..20000];
            Items.Remove(text);
            Items.Insert(0, text);
            if (Items.Count > Capacity) Items.RemoveAt(Items.Count - 1);
            Log.Trace($"Clipboard history: {Items.Count} item(s)");
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Log.Trace($"Clipboard history: busy ({ex.Message}); trying again");
            return false;
        }
    }

    /// <summary>Puts an earlier text back on the clipboard.</summary>
    public static void CopyBack(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            Log.Error("Copying from the clipboard history failed", ex);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
