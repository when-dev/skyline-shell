using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkylineShell.Interop;
using SkylineShell.ViewModels;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static SkylineShell.Interop.NativeMethods;
using static SkylineShell.Interop.Tray;

namespace SkylineShell.Services;

/// <summary>One notification-area icon registered by an app with Shell_NotifyIcon.</summary>
public sealed class TrayIcon : ObservableObject
{
    private ImageSource? _icon;
    private string _tip = "";
    private bool _hidden;

    internal TrayIcon(string id) => Id = id;

    internal string Id { get; }
    internal IntPtr HWnd { get; set; }
    internal uint UID { get; set; }
    internal Guid Guid { get; set; }
    internal uint CallbackMessage { get; set; }
    internal uint Version { get; set; }
    internal bool ShowTip { get; set; }
    /// <summary>The app's current icon handle (owned and kept alive by the app), used when handing the icon back.</summary>
    internal IntPtr AppIcon { get; set; }

    /// <summary>The app re-registered in answer to a TaskbarCreated broadcast, so it will also answer the one sent on exit.</summary>
    internal bool AnswersTaskbarCreated { get; set; }

    /// <summary>The app's own NIM_ADD message (Windows 11 appends data after NOTIFYICONDATA that explorer checks).</summary>
    internal byte[]? RawAdd { get; set; }
    internal uint ProcessId { get; set; }
    internal DateTime LastLeftClick { get; set; }
    internal DateTime LastRightClick { get; set; }

    /// <summary>Executable of the owning app, e.g. "telegram.exe".</summary>
    public string ExeName { get; internal set; } = "";

    /// <summary>Full path of the owning executable.</summary>
    public string ExePath { get; internal set; } = "";

    /// <summary>Stable identity for settings: executable path plus the icon's GUID (or uID). Not the window handle.</summary>
    public string SettingsKey => (ExePath.Length > 0 ? ExePath : ExeName).ToLowerInvariant() + "|" + (Guid != Guid.Empty ? Guid.ToString() : UID.ToString());

    private bool _dropBefore, _justDropped;

    /// <summary>Drag and drop: show the insertion marker before this icon.</summary>
    public bool DropBefore
    {
        get => _dropBefore;
        set => Set(ref _dropBefore, value);
    }

    /// <summary>Drag and drop: briefly true after the icon landed, to play the arrival animation.</summary>
    public bool JustDropped
    {
        get => _justDropped;
        set => Set(ref _justDropped, value);
    }

    /// <summary>Screen rectangle (physical pixels) of the icon in the bar, provided by the view.</summary>
    internal Func<Rect?>? ScreenRect { get; set; }

    public ImageSource? Icon
    {
        get => _icon;
        internal set => Set(ref _icon, value);
    }

    public string Tip
    {
        get => _tip;
        internal set
        {
            if (Set(ref _tip, value)) OnPropertyChanged(nameof(ToolTipText));
        }
    }

    /// <summary>Our tooltip, unless the app draws its own (NOTIFYICON_VERSION_4 without NIF_SHOWTIP).</summary>
    public string? ToolTipText => Version >= 4 && !ShowTip || string.IsNullOrWhiteSpace(_tip) ? null : _tip;

    /// <summary>Hidden by the app itself (NIS_HIDDEN).</summary>
    public bool Hidden
    {
        get => _hidden;
        internal set => Set(ref _hidden, value);
    }

    public string DisplayName => string.IsNullOrWhiteSpace(_tip) ? ExeName : _tip.Split('\n')[0];
}

/// <summary>
/// Hosts the notification area in Skyline Shell (the Shell_TrayWnd protocol used by RetroBar/ManagedShell), adapted so the
/// Windows taskbar keeps working: explorer's taskbar is never moved in the z-order; instead Skyline Shell's hidden
/// Shell_TrayWnd is re-raised whenever a z-order change (EVENT_OBJECT_REORDER) put explorer's above it, so apps'
/// FindWindow("Shell_TrayWnd") reaches Skyline Shell. AppBar and every message Skyline Shell does not handle are forwarded to
/// explorer. Icons are handed back to explorer on exit; a watchdog process re-broadcasts TaskbarCreated if Skyline Shell dies.
/// </summary>
internal sealed class TrayHostService : IDisposable
{
    private const string TrayClass = "Shell_TrayWnd";
    private const string NotifyClass = "TrayNotifyWnd";
    private const uint EVENT_OBJECT_REORDER = 0x8004;

    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, TrayIcon> _byId = [];
    private readonly Dictionary<string, bool> _promoted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Tray.WndProc _wndProc;
    private readonly WinEventProc _reorderProc;
    private IntPtr _tray, _notify, _reorderHook;
    private IntPtr _explorerTray;
    private RegisteredWaitHandle? _explorerWait;
    private bool _classesRegistered;
    private DateTime _selfBroadcastUntil;
    private DateTime _lastBroadcast;
    private DispatcherTimer? _resumeFallback;

    public TrayHostService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _wndProc = WndProc;           // rooted for the lifetime of the window class
        _reorderProc = OnReorder;     // rooted for the lifetime of the hook
    }

    /// <summary>Icons in registration order (UI thread).</summary>
    public System.Collections.ObjectModel.ObservableCollection<TrayIcon> Icons { get; } = [];

    public bool IsHosting { get; private set; }
    public bool Suspended { get; private set; }

    /// <summary>Set of icons or their properties changed.</summary>
    public event Action? Changed;

    // ---------------- lifecycle ----------------

    public void Start()
    {
        if (IsHosting) return;
        IsHosting = true;
        TrayWatchdog.EnsureStarted();
        TrayWatchdog.Released?.Reset();
        CreateWindows();
        _reorderHook = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER, IntPtr.Zero, _reorderProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        WatchExplorer();
        // Ask every app to (re-)add its icons; they now reach our Shell_TrayWnd.
        Log.Info("Tray host started");
        Recollect("hosting started");
    }

    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(25)];
    private DispatcherTimer? _missingCheck;
    private int _recollectRetries;

    /// <summary>
    /// Asks every running app to register its tray icons again (TaskbarCreated). 3, 8, 20 and 45 seconds later, while the
    /// tray is empty or a known tray app is running without an icon, asks again: some apps (Electron) ignore a TaskbarCreated
    /// that comes right after another one, and a tray must never stay empty while apps are running.
    /// </summary>
    public void Recollect(string reason)
    {
        if (!IsHosting) return;
        Log.Trace($"Tray: re-collecting icons ({reason}); {Icons.Count} icon(s) now");
        Broadcast();
        _recollectRetries = 0;
        _missingCheck ??= CreateMissingCheck();
        _missingCheck.Interval = TimeSpan.FromSeconds(3);
        _missingCheck.Stop();
        _missingCheck.Start();
    }

    private DispatcherTimer CreateMissingCheck()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsHosting) return;
            var missing = MissingApps();
            if (Icons.Count > 0 && missing.Count == 0) return;
            _recollectRetries++;
            Log.Trace(Icons.Count == 0
                ? "Tray: no icons arrived; asking the apps once more"
                : $"Tray: running without an icon: {string.Join(", ", missing)}; asking the apps once more");
            Broadcast();
            // Some Electron apps ignore a TaskbarCreated that comes soon after another one: keep asking, further apart.
            if (_recollectRetries < RetryDelays.Length)
            {
                timer.Interval = RetryDelays[_recollectRetries];
                timer.Start();
            }
        };
        return timer;
    }

    /// <summary>Known tray apps (Tray page list) whose program is running but that have no icon here.</summary>
    private List<string> MissingApps()
    {
        var missing = new List<string>();
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in App.Settings.Current.TrayItems)
        {
            if (item.ExePath.Length == 0 || item.Mode == "Hidden" || item.ExePath.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)) continue; // explorer shows icons only now and then
            if (Icons.Any(i => i.ExePath.Equals(item.ExePath, StringComparison.OrdinalIgnoreCase))) continue;
            string name = System.IO.Path.GetFileNameWithoutExtension(item.ExePath);
            foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (WindowActions.GetProcessPath((uint)process.Id) is { } path && path.Equals(item.ExePath, StringComparison.OrdinalIgnoreCase))
                    {
                        missing.Add(item.Name);
                        break;
                    }
                }
            }
        }
        return missing;
    }

    /// <summary>Gives every icon back to explorer and stops hosting.</summary>
    public void Stop()
    {
        if (!IsHosting) return;
        IsHosting = false;
        if (_reorderHook != IntPtr.Zero) UnhookWinEvent(_reorderHook);
        _reorderHook = IntPtr.Zero;
        _explorerWait?.Unregister(null);
        _explorerWait = null;
        _resumeFallback?.Stop();
        DestroyWindows(); // from now on FindWindow("Shell_TrayWnd") finds explorer again

        _explorerTray = FindExplorerTray();
        // Apps that answer TaskbarCreated rebuild their icon from their own state (verified with Electron apps);
        // an explicit hand-back would race that, so it is only used for apps that never answered the broadcast.
        foreach (var icon in Icons.Where(i => !i.AnswersTaskbarCreated)) HandBack(icon);
        Icons.Clear();
        _byId.Clear();
        TrayWatchdog.Released?.Set();
        Broadcast(); // apps that keep their own state re-add anything we could not hand back
        Changed?.Invoke();
        Log.Info("Tray host stopped; icons handed back to explorer");
    }

    public void Dispose() => Stop();

    /// <summary>Called for every TaskbarCreated broadcast. Returns true when it was Skyline Shell's own broadcast.</summary>
    public bool OnTaskbarCreated()
    {
        if (DateTime.UtcNow < _selfBroadcastUntil) return true;
        if (!IsHosting) return false;
        Log.Info("Explorer announced a new taskbar");
        if (Suspended) Resume();
        else
        {
            // Explorer restarted without us seeing it exit: take the tray back.
            EnsureOnTop();
            WatchExplorer();
            _dispatcher.BeginInvoke(DispatcherPriority.Background, Broadcast);
        }
        return false;
    }

    private void Broadcast()
    {
        _selfBroadcastUntil = DateTime.UtcNow.AddSeconds(3);
        _lastBroadcast = DateTime.UtcNow;
        SendNotifyMessage(HWND_BROADCAST, TaskbarCreated, IntPtr.Zero, IntPtr.Zero);
    }

    // ---------------- windows ----------------

    private void CreateWindows()
    {
        var instance = GetModuleHandle(null);
        if (!_classesRegistered)
        {
            foreach (var name in new[] { TrayClass, NotifyClass })
            {
                var wc = new WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                    style = 0x8, // CS_DBLCLKS
                    lpfnWndProc = _wndProc,
                    hInstance = instance,
                    lpszClassName = name,
                };
                if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* already exists */)
                    Log.Info($"RegisterClassEx({name}) failed: {Marshal.GetLastWin32Error()}");
            }
            _classesRegistered = true;
        }

        // Same rectangle as the menu bar, so apps that look at the tray window position their popups up here.
        var primary = MonitorHelper.GetMonitors().FirstOrDefault(m => m.IsPrimary);
        int width = primary?.Bounds.Width ?? 1920;
        int height = (int)Math.Round(32 * (primary?.Scale ?? 1));
        const uint WS_POPUP = 0x80000000, WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
        _tray = CreateWindowEx((uint)(WS_EX_TOPMOST | WS_EX_TOOLWINDOW), TrayClass, "", WS_POPUP | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            primary?.Bounds.Left ?? 0, primary?.Bounds.Top ?? 0, width, height, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        _notify = CreateWindowEx(0, NotifyClass, "", WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS, 0, 0, width, height, _tray, IntPtr.Zero, instance, IntPtr.Zero);
        Suspended = false;
        EnsureOnTop();
    }

    private void DestroyWindows()
    {
        if (_notify != IntPtr.Zero) DestroyWindow(_notify);
        if (_tray != IntPtr.Zero) DestroyWindow(_tray);
        _notify = _tray = IntPtr.Zero;
    }

    /// <summary>
    /// Runs <paramref name="action"/> (Skyline Shell's own SHAppBarMessage calls) with explorer's tray first in FindWindow order.
    /// Shell32 prepares the AppBar request's shared memory for the process that owns the Shell_TrayWnd it finds,
    /// so a request relayed through our window would not be readable by explorer.
    /// </summary>
    public void RunWithExplorerTray(Action action)
    {
        if (_tray == IntPtr.Zero)
        {
            action();
            return;
        }
        SetWindowPos(_tray, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        try
        {
            action();
        }
        finally
        {
            EnsureOnTop();
        }
    }

    /// <summary>Keeps our Shell_TrayWnd first in FindWindow order without touching explorer's taskbar.</summary>
    private void EnsureOnTop()
    {
        if (_tray == IntPtr.Zero) return;
        if (FindWindow(TrayClass, null) != _tray)
            SetWindowPos(_tray, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    // EVENT_OBJECT_REORDER on the desktop window: some top-level window changed z-order.
    private void OnReorder(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == GetDesktopWindow()) EnsureOnTop();
    }

    // ---------------- explorer restarts ----------------

    private IntPtr FindExplorerTray()
    {
        uint own = (uint)Environment.ProcessId;
        for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, TrayClass, null); h != IntPtr.Zero; h = FindWindowEx(IntPtr.Zero, h, TrayClass, null))
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid != own) return h;
        }
        return IntPtr.Zero;
    }

    /// <summary>Waits (thread-pool wait, no polling) for explorer's process to exit.</summary>
    private void WatchExplorer()
    {
        _explorerWait?.Unregister(null);
        _explorerWait = null;
        _explorerTray = FindExplorerTray();
        if (_explorerTray == IntPtr.Zero) return;
        GetWindowThreadProcessId(_explorerTray, out uint pid);
        IntPtr process = OpenProcess(SYNCHRONIZE, false, pid);
        if (process == IntPtr.Zero) return;
        var handle = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true) };
        _explorerWait = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) =>
        {
            handle.Dispose();
            _dispatcher.BeginInvoke(OnExplorerExited);
        }, null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>Explorer died: step aside so the new explorer starts exactly as usual, then take the tray back on TaskbarCreated.</summary>
    private void OnExplorerExited()
    {
        if (!IsHosting) return;
        Log.Info("Explorer exited; tray host suspended until the new taskbar is up");
        DestroyWindows();
        Suspended = true;
        _resumeFallback ??= new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) =>
        {
            _resumeFallback!.Stop();
            if (Suspended && IsHosting) Resume(); // explorer did not come back: keep hosting on our own
        }, _dispatcher);
        _resumeFallback.Start();
    }

    private void Resume()
    {
        _resumeFallback?.Stop();
        foreach (var dead in Icons.Where(i => !IsWindow(i.HWnd)).ToList()) Remove(dead);
        CreateWindows();
        WatchExplorer();
        _dispatcher.BeginInvoke(DispatcherPriority.Background, Broadcast);
        Log.Info("Tray host resumed");
    }

    // ---------------- window procedure ----------------

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        long started = Log.TraceEnabled ? Environment.TickCount64 : 0;
        try
        {
            if (Log.TraceEnabled && hwnd == _tray && msg != WM_COPYDATA && (msg == Tray.WM_COMMAND || msg >= WM_USER))
            {
                var r = WndProcCore(hwnd, msg, wParam, lParam);
                Log.Trace($"Tray msg 0x{msg:X} w=0x{wParam:X} l=0x{lParam:X} -> {r} in {Environment.TickCount64 - started} ms");
                return r;
            }
            if (Log.TraceEnabled && hwnd == _tray && msg == WM_COPYDATA)
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                var r = WndProcCore(hwnd, msg, wParam, lParam);
                long ms = Environment.TickCount64 - started;
                if ((int)cds.dwData != CopyDataNotifyIcon || ms > 50) Log.Trace($"Tray COPYDATA {cds.dwData} -> {r} in {ms} ms");
                return r;
            }
            return WndProcCore(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Error($"Tray message 0x{msg:X} failed", ex);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    private IntPtr WndProcCore(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_COPYDATA && hwnd == _tray)
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                switch ((int)cds.dwData)
                {
                    case CopyDataNotifyIcon:
                        bool handled = HandleNotifyIcon(cds);
                        // Deletes always go on to explorer too: explorer only accepts a delete from the icon's own app,
                        // so this is the one chance to drop a copy it got during a restart race.
                        if (cds.cbData >= 8 && (uint)Marshal.ReadInt32(cds.lpData, 4) == NIM_DELETE)
                        {
                            var forwarded = ForwardCopyData(wParam, cds);
                            return handled ? new IntPtr(1) : forwarded;
                        }
                        if (handled) return new IntPtr(1);
                        break;
                    case CopyDataIconRect:
                        return IconRect(cds);
                }
                return ForwardCopyData(wParam, cds);
            }
            if (hwnd == _tray && (msg == Tray.WM_COMMAND || msg == WM_ACTIVATEAPP || msg is >= WM_USER and < 0xC000))
                return Forward(msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Error($"Tray message 0x{msg:X} failed", ex);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private IntPtr ForwardCopyData(IntPtr wParam, COPYDATASTRUCT cds)
    {
        var target = ExplorerTray();
        if (target == IntPtr.Zero) return IntPtr.Zero;
        SendMessageTimeout(target, WM_COPYDATA, wParam, ref cds, SMTO_ABORTIFHUNG, 5000, out var result);
        return result;
    }

    private IntPtr Forward(uint msg, IntPtr wParam, IntPtr lParam)
    {
        var target = ExplorerTray();
        if (target == IntPtr.Zero) return IntPtr.Zero;
        if (msg == WM_USER + 372) // explorer expects this one posted (ManagedShell does the same)
        {
            PostMessage(target, msg, wParam, lParam);
            return IntPtr.Zero;
        }
        NativeMethods.SendMessageTimeout(target, msg, wParam, lParam, SMTO_ABORTIFHUNG, 5000, out var result);
        return result;
    }

    private IntPtr ExplorerTray()
    {
        if (_explorerTray == IntPtr.Zero || !IsWindow(_explorerTray)) _explorerTray = FindExplorerTray();
        return _explorerTray;
    }

    // ---------------- notify icons ----------------

    /// <summary>Returns true when we handled it; false lets the message go on to explorer.</summary>
    private bool HandleNotifyIcon(COPYDATASTRUCT cds)
    {
        if (cds.cbData < NidOffset + 24) return false;
        IntPtr p = cds.lpData;
        uint message = (uint)Marshal.ReadInt32(p, 4);
        IntPtr nid = p + NidOffset;
        int available = cds.cbData - NidOffset;

        uint hwnd = (uint)Marshal.ReadInt32(nid, 4);
        uint uid = (uint)Marshal.ReadInt32(nid, 8);
        uint flags = (uint)Marshal.ReadInt32(nid, 12);
        Guid guid = (flags & NIF_GUID) != 0 && available >= 952 ? Marshal.PtrToStructure<Guid>(nid + 936) : Guid.Empty;
        string id = guid != Guid.Empty ? "g:" + guid : $"{hwnd:X}:{uid}";
        _byId.TryGetValue(id, out var icon);
        if (Log.TraceEnabled) Log.Trace($"NIM {message} id={id} flags=0x{flags:X} known={icon != null} exe={icon?.ExeName} cb={cds.cbData} sig=0x{Marshal.ReadInt32(p):X} nidSize={Marshal.ReadInt32(nid)}");

        switch (message)
        {
            case NIM_ADD:
                if (icon is null)
                {
                    if (hwnd == 0) return false;
                    icon = new TrayIcon(id) { HWnd = new IntPtr(hwnd), UID = uid, Guid = guid };
                    GetWindowThreadProcessId(icon.HWnd, out uint pid);
                    icon.ProcessId = pid;
                    icon.ExePath = WindowActions.GetProcessPath(pid) ?? "";
                    icon.ExeName = Path.GetFileName(icon.ExePath) is { Length: > 0 } exe ? exe.ToLowerInvariant() : "unknown";
                    Apply(icon, nid, available, flags);
                    icon.RawAdd = Raw(cds);
                    icon.AnswersTaskbarCreated = DateTime.UtcNow - _lastBroadcast < TimeSpan.FromSeconds(10);
                    _byId[id] = icon;
                    Icons.Add(icon);
                    // Drop the copy explorer still has from before Skyline Shell took over (apps that re-add without deleting).
                    SendToExplorer(icon, NIM_DELETE);
                }
                else
                {
                    Apply(icon, nid, available, flags);
                    icon.RawAdd = Raw(cds);
                    if (DateTime.UtcNow - _lastBroadcast < TimeSpan.FromSeconds(10)) icon.AnswersTaskbarCreated = true;
                }
                Changed?.Invoke();
                return true;

            case NIM_MODIFY:
                if (icon is null) return false; // explorer may still own it (added before we started)
                Apply(icon, nid, available, flags);
                Changed?.Invoke();
                return true;

            case NIM_DELETE:
                if (icon is null) return false;
                Remove(icon);
                return true;

            case NIM_SETVERSION:
                if (icon is null) return false;
                icon.Version = available >= 804 ? (uint)Marshal.ReadInt32(nid, 800) : 0;
                return true;

            case NIM_SETFOCUS:
                return icon != null;
        }
        return false;
    }

    private void Apply(TrayIcon icon, IntPtr nid, int available, uint flags)
    {
        if ((flags & NIF_MESSAGE) != 0) icon.CallbackMessage = (uint)Marshal.ReadInt32(nid, 16);
        if ((flags & NIF_ICON) != 0) SetIcon(icon, new IntPtr(Marshal.ReadInt32(nid, 20)));
        if ((flags & NIF_TIP) != 0) icon.Tip = Marshal.PtrToStringUni(nid + 24, available >= 280 ? 128 : 64)?.Split('\0')[0] ?? "";
        if ((flags & NIF_STATE) != 0 && available >= 288)
        {
            uint state = (uint)Marshal.ReadInt32(nid, 280);
            uint mask = (uint)Marshal.ReadInt32(nid, 284);
            if ((mask & NIS_HIDDEN) != 0) icon.Hidden = (state & NIS_HIDDEN) != 0;
        }
        icon.ShowTip = (flags & NIF_SHOWTIP) != 0;
        // NIF_SHOWTIP only exists in NOTIFYICON_VERSION_4. Some apps (Telegram, other Qt apps) do not repeat
        // NIM_SETVERSION when they re-add their icon after TaskbarCreated, which left them at version 0: the right click
        // then lacked WM_CONTEXTMENU and their menu never opened.
        if (icon.Version == 0 && icon.ShowTip) icon.Version = 4;
    }

    private static void SetIcon(TrayIcon icon, IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            icon.Icon = image;
            icon.AppIcon = handle;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException)
        {
            // The app passed an icon handle that is already gone; keep the previous image.
        }
    }

    private void Remove(TrayIcon icon)
    {
        _byId.Remove(icon.Id);
        Icons.Remove(icon);
        Changed?.Invoke();
    }

    private IntPtr IconRect(COPYDATASTRUCT cds)
    {
        if (cds.cbData < 40) return IntPtr.Zero;
        int which = Marshal.ReadInt32(cds.lpData, 4);
        uint hwnd = (uint)Marshal.ReadInt32(cds.lpData, 16);
        uint uid = (uint)Marshal.ReadInt32(cds.lpData, 20);
        var guid = Marshal.PtrToStructure<Guid>(cds.lpData + 24);
        _byId.TryGetValue(guid != Guid.Empty ? "g:" + guid : $"{hwnd:X}:{uid}", out var icon);
        if (icon?.ScreenRect?.Invoke() is not Rect rect) return IntPtr.Zero;
        return which == 1 ? MakeLParam((int)rect.Left, (int)rect.Top) : MakeLParam((int)rect.Right, (int)rect.Bottom);
    }

    // ---------------- talking to explorer ----------------

    private void HandBack(TrayIcon icon)
    {
        if (!IsWindow(icon.HWnd)) return;
        SendToExplorer(icon, NIM_ADD);
        if (icon.Version > 0) SendToExplorer(icon, NIM_SETVERSION);
    }

    private static byte[] Raw(COPYDATASTRUCT cds)
    {
        var bytes = new byte[cds.cbData];
        Marshal.Copy(cds.lpData, bytes, 0, cds.cbData);
        return bytes;
    }

    /// <summary>
    /// Re-sends the app's own NIM_ADD message to explorer with only the message (and, for hand-back, the icon,
    /// tip and version) changed, so explorer sees exactly what Shell_NotifyIcon produced.
    /// </summary>
    private void SendToExplorer(TrayIcon icon, uint message)
    {
        var target = ExplorerTray();
        if (target == IntPtr.Zero || icon.RawAdd is not { Length: >= NidOffset + 24 } template) return;
        var bytes = (byte[])template.Clone();
        BitConverter.GetBytes(message).CopyTo(bytes, 4);
        int nid = NidOffset;
        if (message == NIM_ADD)
        {
            uint flags = BitConverter.ToUInt32(bytes, nid + 12) | NIF_TIP | (icon.AppIcon != IntPtr.Zero ? NIF_ICON : 0);
            BitConverter.GetBytes(flags).CopyTo(bytes, nid + 12);
            if (icon.AppIcon != IntPtr.Zero) BitConverter.GetBytes((int)icon.AppIcon.ToInt64()).CopyTo(bytes, nid + 20);
            if (bytes.Length >= nid + 280)
            {
                Array.Clear(bytes, nid + 24, 256);
                var tip = Encoding.Unicode.GetBytes(icon.Tip.Length > 127 ? icon.Tip[..127] : icon.Tip);
                tip.CopyTo(bytes, nid + 24);
            }
        }
        if (message == NIM_SETVERSION && bytes.Length >= nid + 804) BitConverter.GetBytes(icon.Version).CopyTo(bytes, nid + 800);

        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var cds = new COPYDATASTRUCT { dwData = new IntPtr(CopyDataNotifyIcon), cbData = bytes.Length, lpData = buffer };
            SendMessageTimeout(target, WM_COPYDATA, _tray, ref cds, SMTO_ABORTIFHUNG, 1000, out _);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // ---------------- mouse forwarding ----------------

    private const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WM_NULL = 0x0000;
    private readonly List<IntPtr> _menuHooks = [];
    private WinEventProc? _menuProc;
    private DispatcherTimer? _menuWatchTimer;
    private uint _menuWatchPid;

    /// <summary>
    /// A click on a hosted icon, forwarded the way explorer does it.
    /// button: 0 left, 1 right, 2 middle. Left clicks arrive on release (so a press can turn into a drag).
    /// </summary>
    public void Click(TrayIcon icon, int button, bool doubleClick)
    {
        if (!Validate(icon)) return;
        AllowSetForegroundWindow(icon.ProcessId);
        Log.Trace($"Tray click {(button == 0 ? "left" : button == 1 ? "right" : "middle")}{(doubleClick ? " (double)" : "")} -> {icon.ExeName} v{icon.Version}");
        switch (button)
        {
            case 0:
                if (doubleClick)
                {
                    Send(icon, WM_LBUTTONDBLCLK);
                    Send(icon, WM_LBUTTONUP);
                }
                else
                {
                    Send(icon, WM_LBUTTONDOWN);
                    Send(icon, WM_LBUTTONUP);
                    if (icon.Version >= 3) Send(icon, NIN_SELECT); // explorer sends this for v3 as well
                }
                break;
            case 1:
                // The app's popup menu needs its owner in the foreground to open and to close on outside clicks.
                SetForegroundWindow(icon.HWnd);
                WatchForMenu(icon.ProcessId);
                Send(icon, doubleClick ? WM_RBUTTONDBLCLK : WM_RBUTTONDOWN);
                Send(icon, WM_RBUTTONUP);
                if (icon.Version >= 3) Send(icon, WM_CONTEXTMENU);
                PostMessage(icon.HWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
                break;
            default:
                Send(icon, WM_MBUTTONDOWN);
                Send(icon, WM_MBUTTONUP);
                break;
        }
    }

    public void MouseEnter(TrayIcon icon)
    {
        if (!Validate(icon)) return;
        Send(icon, WM_MOUSEMOVE);
        if (icon.Version >= 4 && !icon.ShowTip) Send(icon, NIN_POPUPOPEN);
    }

    public void MouseLeave(TrayIcon icon)
    {
        if (icon.Version >= 4 && !icon.ShowTip && IsWindow(icon.HWnd)) Send(icon, NIN_POPUPCLOSE);
    }

    /// <summary>
    /// Apps that place their menu at the cursor would cover the bar. For two seconds after a right click,
    /// popups shown by that process (and only that process) are moved to just below the bar.
    /// </summary>
    private void WatchForMenu(uint pid)
    {
        StopMenuWatch();
        _menuWatchPid = pid;
        _menuProc ??= OnMenuEvent;
        _menuHooks.Add(SetWinEventHook(EVENT_SYSTEM_MENUPOPUPSTART, EVENT_SYSTEM_MENUPOPUPSTART, IntPtr.Zero, _menuProc, pid, 0, WINEVENT_OUTOFCONTEXT));
        _menuHooks.Add(SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _menuProc, pid, 0, WINEVENT_OUTOFCONTEXT));
        _menuWatchTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => StopMenuWatch(), _dispatcher);
        _menuWatchTimer.Stop();
        _menuWatchTimer.Start();
    }

    private void StopMenuWatch()
    {
        _menuWatchTimer?.Stop();
        foreach (var hook in _menuHooks.Where(h => h != IntPtr.Zero)) UnhookWinEvent(hook);
        _menuHooks.Clear();
    }

    private void OnMenuEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || GetAncestor(hwnd, GA_ROOT) != hwnd || !IsWindowVisible(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != _menuWatchPid || !GetWindowRect(hwnd, out var rect)) return;
        var monitor = MonitorHelper.FromPoint(rect.Left + rect.Width / 2, rect.Top);
        if (monitor is null) return;
        int barBottom = monitor.Bounds.Top + (int)Math.Round(32 * monitor.Scale);
        // Only popups (menus, small flyouts) that start inside the bar; never full app windows.
        if (rect.Top >= barBottom || rect.Height > monitor.Bounds.Height * 0.85 || rect.Width > monitor.Bounds.Width * 0.6) return;
        int y = barBottom + (int)Math.Round(2 * monitor.Scale);
        int x = Math.Clamp(rect.Left, monitor.Bounds.Left, Math.Max(monitor.Bounds.Left, monitor.Bounds.Right - rect.Width));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        Log.Trace($"Tray menu of pid {pid} moved below the bar ({rect.Left},{rect.Top} -> {x},{y})");
    }

    private bool Validate(TrayIcon icon)
    {
        if (IsWindow(icon.HWnd)) return true;
        Remove(icon); // the app exited without NIM_DELETE
        return false;
    }

    private static void Send(TrayIcon icon, int message)
    {
        GetCursorPos(out var pt);
        // Anchor for v4 apps: just under the icon, so their menus and flyouts open below the bar.
        if (icon.ScreenRect?.Invoke() is Rect rect)
        {
            pt.X = (int)(rect.Left + rect.Width / 2);
            pt.Y = (int)rect.Bottom;
        }
        IntPtr wParam, lParam;
        if (icon.Version >= 4)
        {
            wParam = MakeLParam(pt.X, pt.Y);
            lParam = MakeLParam(message, (int)icon.UID);
        }
        else
        {
            wParam = new IntPtr(icon.UID);
            lParam = new IntPtr(message);
        }
        SendNotifyMessage(icon.HWnd, icon.CallbackMessage, wParam, lParam);
    }

    // ---------------- Windows' own visibility preference ----------------

    /// <summary>Whether Windows shows this app's icon on the taskbar (Settings > Other system tray icons).</summary>
    public bool IsPromotedByWindows(string exeName)
    {
        if (_promoted.Count == 0) LoadPromoted();
        return _promoted.TryGetValue(exeName, out bool promoted) && promoted;
    }

    private void LoadPromoted()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null) return;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name);
                if (key?.GetValue("ExecutablePath") is not string path) continue;
                string exe = Path.GetFileName(path).ToLowerInvariant();
                bool promoted = key.GetValue("IsPromoted") is int value && value == 1;
                _promoted[exe] = (_promoted.TryGetValue(exe, out bool existing) && existing) || promoted;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading NotifyIconSettings failed", ex);
        }
        if (_promoted.Count == 0) _promoted[""] = false; // mark as loaded
    }
}

/// <summary>
/// Separate tiny process (SkylineShell.exe --tray-watchdog PID) that waits on Skyline Shell's process handle.
/// If Skyline Shell ends without releasing the tray (crash, kill), it broadcasts TaskbarCreated so every app
/// re-adds its icon to explorer; if the native taskbar is still hidden, it restores it.
/// It loads no UI framework and uses no CPU while waiting.
/// </summary>
internal static class TrayWatchdog
{
    private static bool _started;

    /// <summary>Set while Skyline Shell holds no tray icons (initially and after a clean hand-back).</summary>
    public static EventWaitHandle? Released { get; private set; }

    /// <summary>Starts the watchdog once per Skyline Shell run (tray hosting and taskbar hiding both need it).</summary>
    public static void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        try
        {
            Released = new EventWaitHandle(true, EventResetMode.ManualReset, $@"Local\SkylineShell.TrayReleased.{Environment.ProcessId}");
            var info = new ProcessStartInfo(Environment.ProcessPath!, $"--tray-watchdog {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Starting the watchdog failed", ex);
        }
    }

    public static int Run(int pid)
    {
        IntPtr process = OpenProcess(SYNCHRONIZE, false, (uint)pid);
        if (process == IntPtr.Zero) return 1;
        EventWaitHandle.TryOpenExisting($@"Local\SkylineShell.TrayReleased.{pid}", out var released);
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        WaitForSingleObject(process, INFINITE);
        CloseHandle(process);
        bool clean = released?.WaitOne(0) == true;
        if (!clean)
        {
            Thread.Sleep(500); // let Windows destroy the dead process's windows first
            SendNotifyMessage(HWND_BROADCAST, RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
        }
        // Clean exits delete the state file after restoring; a leftover file means the taskbar is still hidden.
        if (TaskbarService.HasPendingRestore)
        {
            Thread.Sleep(300);
            TaskbarService.RestoreNow();
        }
        // Likewise for the macOS cursors: a leftover backup means the user's own scheme was not written back.
        if (CursorService.HasPendingRestore) CursorService.RestoreNow();
        if (NotificationBannerSettings.HasPendingRestore) NotificationBannerSettings.RestoreNow();
        return 0;
    }
}
