using System.Text.Json;

namespace SkylineShell.Services;

/// <summary>
/// One release, as described by the signed payload inside latest.json:
/// <code>
/// { "version": "1.1.0", "date": "2027-01-15",
///   "url": "https://github.com/when-dev/skyline-shell/releases/download/v1.1.0/SkylineShell-Setup-1.1.0.exe",
///   "sha256": "64 hex characters", "size": 58740000,
///   "minimumVersion": "1.0.0", "mandatory": false,
///   "notes": { "en": "...", "ru": "...", "uk": "..." },
///   "notesUrl": "https://when-dev.github.io/skyline-shell/#changelog" }
/// </code>
/// Only HTTPS links are accepted. Any missing or malformed required field rejects the whole manifest.
/// </summary>
internal sealed record UpdateManifest(
    UpdateVersion Version,
    string Date,
    Uri InstallerUrl,
    string Sha256,
    long Size,
    UpdateVersion? MinimumVersion,
    bool Mandatory,
    IReadOnlyDictionary<string, string> Notes,
    Uri? NotesUrl)
{
    /// <summary>Installers are about 60 MB; anything far bigger is not ours.</summary>
    public const long MaxInstallerSize = 500L * 1024 * 1024;

    public static UpdateManifest Parse(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The update manifest is not a JSON object");

        var version = UpdateVersion.Parse(RequiredString(root, "version"));
        var url = HttpsUri(RequiredString(root, "url"), "url");
        string sha256 = RequiredString(root, "sha256").Trim().ToLowerInvariant();
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) throw new FormatException("sha256 must be 64 hex characters");
        if (!root.TryGetProperty("size", out var sizeElement) || !sizeElement.TryGetInt64(out long size) || size <= 0 || size > MaxInstallerSize)
            throw new FormatException("size is missing or out of range");

        UpdateVersion? minimum = root.TryGetProperty("minimumVersion", out var min) && min.ValueKind == JsonValueKind.String
            ? UpdateVersion.Parse(min.GetString()!)
            : null;
        bool mandatory = root.TryGetProperty("mandatory", out var m) && m.ValueKind == JsonValueKind.True;

        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.Object)
            foreach (var note in n.EnumerateObject())
                if (note.Value.ValueKind == JsonValueKind.String) notes[note.Name] = note.Value.GetString()!;

        Uri? notesUrl = root.TryGetProperty("notesUrl", out var nu) && nu.ValueKind == JsonValueKind.String
            ? HttpsUri(nu.GetString()!, "notesUrl")
            : null;
        string date = root.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";

        return new UpdateManifest(version, date, url, sha256, size, minimum, mandatory, notes, notesUrl);
    }

    /// <summary>The release notes in <paramref name="language"/> ("en", "ru", "uk"), else English, else any.</summary>
    public string NotesFor(string language) =>
        Notes.TryGetValue(language, out var text) || Notes.TryGetValue("en", out text) ? text : Notes.Values.FirstOrDefault() ?? "";

    /// <summary>A newer release than <paramref name="current"/>; nothing older or equal is ever installed (no downgrades).</summary>
    public bool IsNewerThan(UpdateVersion current) => Version > current;

    /// <summary>
    /// Must be installed without asking: newer than the running version and marked mandatory, or the running version is
    /// below the minimum. A replayed older manifest can therefore never force anything.
    /// </summary>
    public bool IsRequiredFor(UpdateVersion current) =>
        IsNewerThan(current) && (Mandatory || (MinimumVersion is { } minimum && current < minimum));

    private static string RequiredString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new FormatException($"'{name}' is missing");

    private static Uri HttpsUri(string text, string name) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : throw new FormatException($"'{name}' must be an https:// link");
}
