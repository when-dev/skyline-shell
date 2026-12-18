namespace SkylineShell.Services;

/// <summary>
/// A release version, major.minor.patch with numeric parts, so 1.9.0 &lt; 1.10.0 (a string compare would say otherwise).
/// A leading "v" and a "-suffix" or "+build" part are ignored.
/// </summary>
internal readonly record struct UpdateVersion(int Major, int Minor, int Patch) : IComparable<UpdateVersion>
{
    /// <summary>The running app's version (from the project's &lt;Version&gt;).</summary>
    public static UpdateVersion Current { get; } = FromAssembly();

    public static bool TryParse(string? text, out UpdateVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string core = text.Trim().TrimStart('v', 'V');
        int cut = core.IndexOfAny(['-', '+']);
        if (cut >= 0) core = core[..cut];
        var parts = core.Split('.');
        if (parts.Length is < 1 or > 3) return false;
        var numbers = new int[3];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out numbers[i]))
                return false;
        version = new UpdateVersion(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    public static UpdateVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a version (major.minor.patch)");

    public int CompareTo(UpdateVersion other) => (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));

    public static bool operator <(UpdateVersion a, UpdateVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(UpdateVersion a, UpdateVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(UpdateVersion a, UpdateVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(UpdateVersion a, UpdateVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    private static UpdateVersion FromAssembly()
    {
        var v = typeof(UpdateVersion).Assembly.GetName().Version;
        return v is null ? default : new UpdateVersion(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }
}
