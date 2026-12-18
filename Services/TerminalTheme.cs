using System.IO;
using System.Text.Json;

namespace SkylineShell.Services;

/// <summary>Reads the background colour of the default Windows Terminal profile.</summary>
internal static class TerminalTheme
{
    // Background colours of the schemes that ship with Windows Terminal.
    private static readonly Dictionary<string, string> BuiltInSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Campbell"] = "#0C0C0C",
        ["Campbell Powershell"] = "#012456",
        ["Vintage"] = "#000000",
        ["One Half Dark"] = "#282C34",
        ["One Half Light"] = "#FFFFFF",
        ["Solarized Dark"] = "#002B36",
        ["Solarized Light"] = "#FDF6E3",
        ["Tango Dark"] = "#000000",
        ["Tango Light"] = "#FFFFFF",
        ["Dark+"] = "#1E1E1E",
        ["Dark Modern"] = "#1F1F1F",
        ["Ottosson"] = "#000000",
        ["CGA"] = "#000000",
        ["IBM 5153"] = "#000000",
    };

    /// <summary>Returns (#RRGGBB, description) or an error message.</summary>
    public static (string? Color, string Message) ReadDefaultBackground()
    {
        string? path = FindSettings();
        if (path is null) return (null, "Windows Terminal settings.json was not found.");
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var doc = JsonDocument.Parse(File.ReadAllText(path), options);
            var root = doc.RootElement;

            string? defaultGuid = Str(root, "defaultProfile");
            JsonElement? defaults = null, profile = null;
            if (root.TryGetProperty("profiles", out var profiles))
            {
                if (profiles.ValueKind == JsonValueKind.Object)
                {
                    if (profiles.TryGetProperty("defaults", out var d)) defaults = d;
                    if (profiles.TryGetProperty("list", out var list)) profile = FindProfile(list, defaultGuid);
                }
                else if (profiles.ValueKind == JsonValueKind.Array)
                {
                    profile = FindProfile(profiles, defaultGuid);
                }
            }

            // A background set directly on the profile (or defaults) wins over the scheme.
            if (Str(profile, "background") is { } direct) return (direct, $"profile background {direct}");
            if (Str(defaults, "background") is { } shared) return (shared, $"default background {shared}");

            string scheme = SchemeName(profile) ?? SchemeName(defaults) ?? "Campbell";
            if (root.TryGetProperty("schemes", out var schemes) && schemes.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in schemes.EnumerateArray())
                {
                    if (string.Equals(Str(s, "name"), scheme, StringComparison.OrdinalIgnoreCase) && Str(s, "background") is { } bg)
                        return (bg, $"scheme “{scheme}” {bg}");
                }
            }
            return BuiltInSchemes.TryGetValue(scheme, out var builtIn)
                ? (builtIn, $"built-in scheme “{scheme}” {builtIn}")
                : (null, $"Color scheme “{scheme}” has no background.");
        }
        catch (Exception ex)
        {
            Log.Error("Reading Windows Terminal settings failed", ex);
            return (null, "Windows Terminal settings could not be read.");
        }
    }

    private static string? FindSettings()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var packages = Path.Combine(local, "Packages");
        var candidates = new List<string>();
        if (Directory.Exists(packages))
        {
            foreach (var dir in Directory.EnumerateDirectories(packages, "Microsoft.WindowsTerminal*"))
                candidates.Add(Path.Combine(dir, "LocalState", "settings.json"));
        }
        candidates.Add(Path.Combine(local, "Microsoft", "Windows Terminal", "settings.json")); // unpackaged install
        return candidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private static JsonElement? FindProfile(JsonElement list, string? guid)
    {
        if (list.ValueKind != JsonValueKind.Array || guid is null) return null;
        foreach (var p in list.EnumerateArray())
        {
            if (string.Equals(Str(p, "guid"), guid, StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    /// <summary>colorScheme is either a name or { "dark": name, "light": name }.</summary>
    private static string? SchemeName(JsonElement? element)
    {
        if (element is not { } e || !e.TryGetProperty("colorScheme", out var value)) return null;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Object) return Str(value, App.Theme.IsDark ? "dark" : "light") ?? Str(value, "dark");
        return null;
    }

    private static string? Str(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
