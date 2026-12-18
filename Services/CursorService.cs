using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// "Use macOS cursors": while Skyline Shell runs, the cursor scheme points to the .cur/.ani files in the Cursors folder next to
/// SkylineShell.exe (HKCU\Control Panel\Cursors + SPI_SETCURSORS). The user's own scheme is saved to a backup file first and
/// written back when the option is turned off, when Skyline Shell quits, by the watchdog when Skyline Shell is killed, at the next
/// start after a crash, and by "SkylineShell.exe --restore-cursors". The backup file existing means "cursors still applied".
/// No WPF types here: the watchdog process uses it too.
/// </summary>
internal static class CursorService
{
    private const string Key = @"Control Panel\Cursors";
    private const string SchemeName = "Skyline Shell macOS";
    private const int SPI_SETCURSORS = 0x0057, SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;

    /// <summary>Windows cursor role (registry value) → file of the pack (El Capitan, no shadow, normal size).</summary>
    private static readonly (string Role, string File)[] Roles =
    [
        ("Arrow", "Normal.cur"),
        ("Help", "Help.cur"),
        ("AppStarting", "Working.ani"),        // working in background
        ("Wait", "Busy.ani"),
        ("Crosshair", "Precision.cur"),
        ("IBeam", "Text.cur"),
        ("NWPen", "Handwriting.cur"),
        ("No", "Unavailable.cur"),
        ("SizeNS", "Vertical Resize.cur"),
        ("SizeWE", "Horizontal Resize.cur"),
        ("SizeNWSE", "Diagonal Resize 1.cur"),
        ("SizeNESW", "Diagonal Resize 2.cur"),
        ("SizeAll", "Move.cur"),
        ("UpArrow", "Alternate.cur"),
        ("Hand", "Link.cur"),
        ("Pin", "Pin.cur"),                    // location select
        ("Person", "Person.cur"),              // person select
    ];

    /// <summary>Values saved and restored: every role, the scheme name ("" = default value) and its source.</summary>
    private static IEnumerable<string> SavedValues => Roles.Select(r => r.Role).Append("").Append("Scheme Source");

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Cursors");

    /// <summary>The cursor files ship with this build (local builds only: see README for the licence).</summary>
    public static bool Available => Roles.All(r => File.Exists(Path.Combine(Folder, r.File)));

    private static string BackupPath => Path.Combine(Log.Folder, "cursors-original.txt");

    /// <summary>macOS cursors are applied and the user's scheme has not been written back yet.</summary>
    public static bool HasPendingRestore => File.Exists(BackupPath);

    public static bool IsApplied { get; private set; }

    /// <summary>Saves the user's scheme (once) and switches to the bundled cursors.</summary>
    public static void Apply()
    {
        if (!Available)
        {
            Log.Info($"macOS cursors: the files are not in {Folder}; leaving the cursors alone");
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (!HasPendingRestore) SaveBackup(key);
            foreach (var (role, file) in Roles)
                key.SetValue(role, Path.Combine(Folder, file), RegistryValueKind.ExpandString);
            key.SetValue("", SchemeName);
            key.SetValue("Scheme Source", 1, RegistryValueKind.DWord); // a user scheme
            Reload();
            IsApplied = true;
            Log.Info("macOS cursors applied");
        }
        catch (Exception ex)
        {
            Log.Error("Applying the macOS cursors failed; restoring the previous ones", ex);
            RestoreNow();
        }
    }

    /// <summary>Writes the saved scheme back and deletes the backup. Safe to call any number of times, from any process.</summary>
    public static void RestoreNow()
    {
        IsApplied = false;
        if (!HasPendingRestore) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            foreach (var line in File.ReadAllLines(BackupPath))
            {
                var parts = line.Split('\t', 3);
                if (parts.Length != 3) continue;
                string name = parts[0];
                switch (parts[1])
                {
                    case "-":
                        key.DeleteValue(name, throwOnMissingValue: false);
                        break;
                    case "DWord":
                        key.SetValue(name, int.Parse(parts[2]), RegistryValueKind.DWord);
                        break;
                    default:
                        key.SetValue(name, parts[2], Enum.Parse<RegistryValueKind>(parts[1]));
                        break;
                }
            }
            Reload();
            File.Delete(BackupPath);
            Log.Info("Cursors: the user's own scheme was restored");
        }
        catch (Exception ex)
        {
            Log.Error("Restoring the cursors failed", ex);
        }
    }

    private static void SaveBackup(RegistryKey key)
    {
        var lines = new List<string>();
        foreach (string name in SavedValues)
        {
            object? value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null)
            {
                lines.Add($"{name}\t-\t");
                continue;
            }
            var kind = key.GetValueKind(name);
            string text = Convert.ToString(value) ?? "";
            // A crash that lost the backup must not make Skyline Shell's own files "the original": fall back to Windows' default.
            if (text.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) text = "";
            if (name == "" && text == SchemeName) text = "";
            lines.Add($"{name}\t{kind}\t{text}");
        }
        Directory.CreateDirectory(Log.Folder);
        string tmp = BackupPath + ".tmp";
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, BackupPath, overwrite: true);
        Log.Info("Cursors: the user's scheme was saved");
    }

    private static void Reload() => SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, IntPtr value, int winIni);
}
