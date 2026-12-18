using System.Runtime.InteropServices;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

/// <summary>
/// Win+A (Skyline Shell Control Center instead of Windows Quick Settings) and, optionally, Win+N (Skyline Shell calendar instead of the
/// Windows notification centre), decided inside the existing low-level keyboard hook (<see cref="KeyboardLayoutService"/>).
/// Rules that keep the keyboard safe:
/// <list type="bullet">
/// <item>The Win key itself is never swallowed, so it can never be left "stuck"; only the A or N key-down, its
/// auto-repeats and its key-up are swallowed.</item>
/// <item>Only plain Win+A / Win+N: with Ctrl, Alt or Shift also held, or any other Win combination, everything passes.</item>
/// <item>Windows opens Start when Win is released with no other key seen in between. Because A never reaches it, a dummy
/// key (VK 0xFF, which maps to nothing) is sent right after, tagged so the hook lets it through.</item>
/// <item>When the options are off, or there is no menu bar to open the panel under, nothing is intercepted and Windows
/// behaves as usual. The hook thread itself stops when nothing needs it.</item>
/// </list>
/// The decision runs on the hook thread and only reads flags; the panel is opened on the UI thread.
/// </summary>
internal static class WinHotkeys
{
    private static readonly IntPtr Marker = new(0x4D42_0001); // dwExtraInfo of our own dummy key

    /// <summary>Set from the UI thread: the effective options (master switch, module switch and a menu bar to open under).</summary>
    public static volatile bool WinA;
    public static volatile bool WinN;

    /// <summary>Called on the UI thread: "A" or "N".</summary>
    public static Action<char>? Pressed;

    private static bool _winLeft, _winRight, _ctrl, _alt, _shift;
    private static uint _swallowing;

    /// <summary>Hook thread: true to swallow this key event.</summary>
    public static bool ShouldSwallow(uint vk, bool down, bool up, IntPtr extraInfo)
    {
        if (extraInfo == Marker) return false;
        switch (vk)
        {
            case 0x5B: _winLeft = down; break;
            case 0x5C: _winRight = down; break;
            case 0x11 or 0xA2 or 0xA3: _ctrl = down; break;
            case 0x12 or 0xA4 or 0xA5: _alt = down; break;
            case 0x10 or 0xA0 or 0xA1: _shift = down; break;
        }
        if (_swallowing != 0 && vk == _swallowing)
        {
            if (up) _swallowing = 0;
            return true; // auto-repeat, then the key-up of the key we took
        }
        if (!down || !(_winLeft || _winRight) || _ctrl || _alt || _shift) return false;
        char key = vk switch
        {
            0x41 when WinA => 'A',
            0x4E when WinN => 'N',
            _ => '\0',
        };
        if (key == '\0') return false;
        _swallowing = vk;
        SendDummyKey();
        var pressed = Pressed;
        if (pressed != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => pressed(key));
        return true;
    }

    /// <summary>A key event Windows maps to nothing, so releasing Win does not open Start.</summary>
    private static void SendDummyKey()
    {
        var inputs = new INPUT[2];
        for (int i = 0; i < 2; i++)
        {
            inputs[i] = new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wVk = 0xFF, dwFlags = i == 1 ? KEYEVENTF_KEYUP : 0, dwExtraInfo = Marker } },
            };
        }
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>The hook thread stopped: forget held keys so a later start begins clean.</summary>
    public static void Reset()
    {
        _winLeft = _winRight = _ctrl = _alt = _shift = false;
        _swallowing = 0;
    }
}
