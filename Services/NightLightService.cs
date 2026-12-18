using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// Night light on/off through its CloudStore state blob, the same value the Settings app writes
/// (verified on this machine: Settings reflects a change made here immediately).
/// Layout: byte 18 is the payload length (0x13 = off, 0x15 = on); "on" inserts 0x10 0x00 at offset 23;
/// bytes 10–14 are a LEB128 Unix timestamp that must advance for Windows to apply the change.
/// </summary>
internal static class NightLightService
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    /// <summary>null when the blob is missing or in a layout we do not recognise (the tile is then hidden).</summary>
    public static bool? IsOn()
    {
        var data = Read();
        if (data is null || data.Length < 26) return null;
        return data[18] switch
        {
            0x15 when data[23] == 0x10 && data[24] == 0x00 => true,
            0x13 => false,
            _ => null,
        };
    }

    public static bool Set(bool on)
    {
        var data = Read();
        if (data is null || IsOn() is not bool current) return false;
        if (current == on) return true;
        byte[] next;
        if (on)
        {
            next = [.. data[..23], 0x10, 0x00, .. data[23..]];
            next[18] = 0x15;
        }
        else
        {
            next = [.. data[..23], .. data[25..]];
            next[18] = 0x13;
        }
        if (!WriteTimestamp(next)) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            key?.SetValue("Data", next, RegistryValueKind.Binary);
            return key != null;
        }
        catch (Exception ex)
        {
            Log.Error("Changing Night light failed", ex);
            return false;
        }
    }

    private static byte[]? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue("Data") as byte[];
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Bytes 10–14: 5-byte LEB128 Unix time, preceded by the 0x2A 0x06 field header.</summary>
    private static bool WriteTimestamp(byte[] data)
    {
        if (data[8] != 0x2A || data[9] != 0x06) return false;
        ulong value = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        for (int i = 0; i < 5; i++)
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (i < 4) b |= 0x80;
            data[10 + i] = b;
        }
        return true;
    }
}
