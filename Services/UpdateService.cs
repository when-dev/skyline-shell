using System.IO;
using System.Net.Http;
using System.Windows.Threading;

namespace SkylineShell.Services;

/// <summary>
/// Update checks: about 60 s after start and then every 24 h (never in "Off" mode), plus "Check for updates" in
/// Preferences. A check downloads latest.json (a few KB, 10 s timeout, HTTPS only, no cookies), verifies its signature
/// and compares versions. Failures are silent: logged, shown in Preferences, never a dialog. Nothing runs between
/// checks except one timer; no extra process.
/// </summary>
internal static class UpdateService
{
    /// <summary>The one place the update source is configured.</summary>
    public const string ManifestUrl = "https://when-dev.github.io/skyline-shell/latest.json";
    public const string ReleasesUrl = "https://github.com/when-dev/skyline-shell/releases";

    public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Failed }

    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(60), Interval = TimeSpan.FromHours(24);
    private static DispatcherTimer? _timer;
    private static bool _busy;

    public static UpdateState State { get; private set; } = UpdateState.Idle;
    public static string Message { get; private set; } = "";
    public static UpdateManifest? Available { get; private set; }

    /// <summary>Raised on the UI thread whenever <see cref="State"/> or <see cref="Message"/> changes.</summary>
    public static event Action? Changed;

    // ---- test hooks (the self-test serves manifests and installers from memory and checks other keys) ----
    internal static Func<Uri, Task<byte[]>>? FetchOverride;
    internal static string? PublicKeyOverride;

    private static AppSettings Settings => App.Settings.Current;
    public static bool Off => string.Equals(Settings.UpdateMode, "Off", StringComparison.OrdinalIgnoreCase);
    public static bool Automatic => string.Equals(Settings.UpdateMode, "Automatic", StringComparison.OrdinalIgnoreCase);

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstCheck };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Interval;
            if (!Off) await CheckAsync(manual: false);
        };
        _timer.Start();
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    /// <summary>Downloads and verifies latest.json. Never throws; the outcome is in <see cref="State"/>.</summary>
    public static async Task CheckAsync(bool manual)
    {
        if (_busy) return;
        _busy = true;
        Set(UpdateState.Checking, "Checking for updates…");
        try
        {
            byte[] json = await FetchAsync(new Uri(ManifestUrl), UpdateVerifier.MaxManifestBytes, TimeSpan.FromSeconds(10));
            var manifest = UpdateVerifier.VerifyManifest(json, PublicKeyOverride);
            App.Settings.Update(s => s.LastUpdateCheckUtc = DateTime.UtcNow);
            if (manifest.IsNewerThan(UpdateVersion.Current))
            {
                Available = manifest;
                Log.Info($"Update: {manifest.Version} is available (running {UpdateVersion.Current})");
                Set(UpdateState.Available, $"Skyline Shell {manifest.Version} is available.");
                OnAvailable(manifest, manual);
            }
            else
            {
                Available = null;
                Set(UpdateState.UpToDate, "Skyline Shell is up to date.");
            }
        }
        catch (Exception ex)
        {
            // Offline, a timeout, a bad signature: never a dialog, just the log and the line in Preferences.
            Log.Info($"Update check failed: {ex.GetType().Name}: {ex.Message}");
            Set(UpdateState.Failed, ex is UpdateException ? ex.Message : "Couldn't check for updates (offline?).");
        }
        finally
        {
            _busy = false;
        }
    }

    private static void OnAvailable(UpdateManifest manifest, bool manual)
    {
        // Installing comes next; for now Preferences shows the new version.
    }

    /// <summary>GETs a small HTTPS resource with a size cap and a timeout.</summary>
    private static async Task<byte[]> FetchAsync(Uri uri, int maxBytes, TimeSpan timeout)
    {
        if (uri.Scheme != Uri.UriSchemeHttps) throw new UpdateException("Only https:// links are used for updates");
        if (FetchOverride != null) return await FetchOverride(uri);
        using var client = NewClient(timeout);
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > maxBytes) throw new UpdateException("The update manifest is too large");
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new UpdateException("The update manifest is too large");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static HttpClient NewClient(TimeSpan timeout)
    {
        // A fresh client per check: nothing stays open between checks once 24 h apart.
        var handler = new SocketsHttpHandler { UseCookies = false, MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(10) };
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SkylineShell/{UpdateVersion.Current}");
        return client;
    }

    private static void Set(UpdateState state, string message)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }
}
