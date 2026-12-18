using System.IO;

namespace SkylineShell.Services;

/// <summary>Append-only log in %APPDATA%\SkylineShell\log.txt, rotated at 1 MB.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SkylineShell");
    private static readonly string FilePath = Path.Combine(Folder, "log.txt");

    private static readonly bool TraceFromEnvironment = Environment.GetEnvironmentVariable("SKYLINESHELL_TRACE") is { Length: > 0 };

    /// <summary>Debug level (tray protocol, keyboard layout, panels): "LogLevel": "Debug" in settings.json or SKYLINESHELL_TRACE=1. Off by default.</summary>
    public static bool TraceEnabled => TraceFromEnvironment || DebugFromSettings;

    /// <summary>Set from settings.json (LogLevel).</summary>
    public static bool DebugFromSettings { get; set; }

    public static void Info(string message) => Write("INFO", message);

    public static void Trace(string message)
    {
        if (TraceEnabled) Write("DEBUG", message);
    }

    public static void Error(string context, Exception? ex) => Write("ERROR", ex is null ? context : $"{context}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_048_576)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
