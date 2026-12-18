using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Keyboard layout (ENG / РУС / УКР …) of the thread that has the keyboard focus, and switching.
///
/// Windows has no cross-process "layout changed" event (TSF/IMM notifications only reach the thread whose
/// layout changed), so the indicator is updated:
///  - on foreground-window changes (WinEvent, via <see cref="ActiveWindowService"/>), and
///  - after the user's layout-switch hotkey (Alt+Shift / Ctrl+Shift / grave accent as configured in
///    HKCU\Keyboard Layout\Toggle, plus Win+Space) is released: a short burst of re-reads at
///    30, 80, 150, 300 and 600 ms, then nothing. Ordinary typing (Shift for capitals) does not trigger reads.
/// The low-level keyboard hook runs on its own thread with a minimal message loop so typing never waits on the UI.
/// </summary>
internal sealed class KeyboardLayoutService : IDisposable
{
    private static readonly int[] BurstOffsetsMs = [30, 80, 150, 300, 600];

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _burst;
    private readonly Dictionary<IntPtr, (string Short, string Long)> _names = [];
    private readonly Stopwatch _burstClock = new();
    private int _burstStep;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private LowLevelKeyboardProc? _proc;
    private IntPtr _current;

    // Hook-thread state.
    private bool _alt, _ctrl, _shift, _win, _armed;
    private bool _altShiftHotkey = true, _ctrlShiftHotkey, _graveHotkey;

    public KeyboardLayoutService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _burst = new DispatcherTimer(DispatcherPriority.Send, dispatcher);
        _burst.Tick += OnBurstTick;
    }

    public string ShortName { get; private set; } = "";
    public string LongName { get; private set; } = "";

    public event Action? Changed;

    public void Start()
    {
        ReadHotkeys();
        App.ActiveWindow.Changed += OnForegroundChanged;
        Refresh();
    }

    /// <summary>
    /// The low-level hook runs only while something needs it (the layout indicator, Win+A or Win+N in the menu bar);
    /// turning everything off, or Skyline Shell's master switch, unhooks it.
    /// </summary>
    public void SetHookEnabled(bool enabled)
    {
        if (enabled == (_hookThread != null)) return;
        if (enabled)
        {
            _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "Skyline Shell keyboard hook" };
            _hookThread.Start();
            Log.Info("Keyboard hook on");
            return;
        }
        for (int i = 0; i < 40 && _hookThreadId == 0 && _hookThread.IsAlive; i++) Thread.Sleep(5); // it is still starting
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _hookThread = null;
        _hookThreadId = 0;
        Log.Info("Keyboard hook off");
    }

    public bool HookRunning => _hookThread != null;

    /// <summary>Reads the layout now; returns true when it changed.</summary>
    public bool Refresh()
    {
        IntPtr hkl = CurrentLayout();
        if (hkl == IntPtr.Zero || hkl == _current) return false;
        _current = hkl;
        (ShortName, LongName) = Describe(hkl);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Layout of the thread owning the keyboard focus (focus window, else active, else foreground window).</summary>
    private static IntPtr CurrentLayout()
    {
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out uint pid);
        if (foreground == IntPtr.Zero || pid == Environment.ProcessId)
            foreground = App.ActiveWindow.Hwnd; // one of our panels is active: use the app behind it
        uint thread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref info))
        {
            var focus = info.hwndFocus != IntPtr.Zero ? info.hwndFocus : info.hwndActive;
            if (focus != IntPtr.Zero) thread = GetWindowThreadProcessId(focus, out _);
        }
        return GetKeyboardLayout(thread);
    }

    private void OnForegroundChanged()
    {
        Refresh();
        StartBurst("foreground change", [80]); // a newly focused app can apply the shared layout a moment later
    }

    /// <summary>Switches the foreground app to the next installed layout (with the default per-user input setting this applies everywhere).</summary>
    public void SwitchToNext()
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count < 2) return;
        var layouts = new IntPtr[count];
        GetKeyboardLayoutList(count, layouts);
        int index = Array.IndexOf(layouts, _current);
        var next = layouts[(index + 1) % count];
        var target = App.ActiveWindow.Hwnd != IntPtr.Zero ? App.ActiveWindow.Hwnd : GetForegroundWindow();
        PostMessage(target, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, next);
        StartBurst("indicator click", BurstOffsetsMs);
    }

    // ---------------- burst re-reads ----------------

    private int[] _offsets = BurstOffsetsMs;

    private void StartBurst(string reason, int[] offsets)
    {
        _offsets = offsets;
        _burstStep = 0;
        _burstClock.Restart();
        _burst.Stop();
        _burst.Interval = TimeSpan.FromMilliseconds(offsets[0]);
        _burst.Start();
        Log.Trace($"Layout: burst after {reason}");
    }

    private void OnBurstTick(object? sender, EventArgs e)
    {
        _burst.Stop();
        if (Refresh()) Log.Trace($"Layout: {ShortName} after {_burstClock.ElapsedMilliseconds} ms");
        if (++_burstStep >= _offsets.Length) return; // burst done: no further reads until the next hotkey
        _burst.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _offsets[_burstStep] - _burstClock.ElapsedMilliseconds));
        _burst.Start();
    }

    // ---------------- low-level keyboard hook (hotkeys only) ----------------

    /// <summary>HKCU\Keyboard Layout\Toggle: "Language Hotkey"/"Layout Hotkey" = 1 Alt+Shift, 2 Ctrl+Shift, 3 none, 4 grave accent.</summary>
    private void ReadHotkeys()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Toggle");
            var values = new[] { key?.GetValue("Language Hotkey") ?? key?.GetValue("Hotkey") ?? "1", key?.GetValue("Layout Hotkey") ?? "3" }
                .Select(v => v?.ToString()).ToList();
            _altShiftHotkey = values.Contains("1");
            _ctrlShiftHotkey = values.Contains("2");
            _graveHotkey = values.Contains("4");
            Log.Info($"Layout hotkeys: Alt+Shift={_altShiftHotkey} Ctrl+Shift={_ctrlShiftHotkey} Grave={_graveHotkey} Win+Space=True");
        }
        catch (Exception ex)
        {
            Log.Error("Reading the layout hotkeys failed", ex);
        }
    }

    private void HookLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _proc = HookProc;
        var hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero)
        {
            Log.Info($"Keyboard hook unavailable ({Marshal.GetLastWin32Error()}); layout updates on app switch only");
            return;
        }
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
        {
            // No windows on this thread; the loop only exists to service the hook.
        }
        UnhookWindowsHookEx(hook);
        _alt = _ctrl = _shift = _win = _armed = false;
        WinHotkeys.Reset();
    }

    private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;

    private IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            uint vk = info.vkCode;
            bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
            bool up = wParam == WM_KEYUP || wParam == WM_SYSKEYUP;
            if ((down || up) && WinHotkeys.ShouldSwallow(vk, down, up, info.dwExtraInfo)) return new IntPtr(1);
            if (down || up) Track(vk, down);
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Arms on a switch hotkey and fires a read burst when it is released.</summary>
    private void Track(uint vk, bool down)
    {
        switch (vk)
        {
            case 0x12 or 0xA4 or 0xA5: _alt = down; break;           // Alt
            case 0x11 or 0xA2 or 0xA3: _ctrl = down; break;          // Ctrl
            case 0x10 or 0xA0 or 0xA1: _shift = down; break;         // Shift
            case 0x5B or 0x5C: _win = down; break;                   // Win
        }
        if (down)
        {
            if ((_altShiftHotkey && _alt && _shift) || (_ctrlShiftHotkey && _ctrl && _shift) ||
                (_win && vk == 0x20) || (_graveHotkey && vk == 0xC0 && !_alt && !_ctrl && !_shift) ||
                vk is 0x15 or 0x19) // dedicated language keys
            {
                _armed = true;
            }
            return;
        }
        if (!_armed) return;
        bool released = vk is 0x12 or 0xA4 or 0xA5 or 0x11 or 0xA2 or 0xA3 or 0x10 or 0xA0 or 0xA1 or 0x20 or 0x5B or 0x5C or 0xC0 or 0x15 or 0x19;
        if (!released) return;
        _armed = _win && vk == 0x20; // Win still held after Win+Space: further Space presses cycle again
        _dispatcher.BeginInvoke(DispatcherPriority.Send, () => StartBurst($"hotkey (vk 0x{vk:X2} released)", BurstOffsetsMs));
    }

    private (string Short, string Long) Describe(IntPtr hkl)
    {
        if (_names.TryGetValue(hkl, out var cached)) return cached;
        uint langId = (uint)(hkl.ToInt64() & 0xFFFF);
        var buffer = new StringBuilder(128);
        string locale = LCIDToLocaleName(langId, buffer, buffer.Capacity, 0) > 0 ? buffer.ToString() : "";
        buffer.Clear();
        // Like the Windows taskbar: first three letters of the language's own name (English → ENG, русский → РУС).
        string native = locale.Length > 0 && GetLocaleInfoEx(locale, LOCALE_SNATIVELANGUAGENAME, buffer, buffer.Capacity) > 0 ? buffer.ToString() : locale;
        buffer.Clear();
        string display = locale.Length > 0 && GetLocaleInfoEx(locale, LOCALE_SLOCALIZEDDISPLAYNAME, buffer, buffer.Capacity) > 0 ? buffer.ToString() : native;
        string shortName = native.Length >= 3 ? native[..3].ToUpperInvariant() : native.ToUpperInvariant();
        var result = (shortName, display);
        _names[hkl] = result;
        return result;
    }

    public void Dispose()
    {
        App.ActiveWindow.Changed -= OnForegroundChanged;
        _burst.Stop();
        if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
