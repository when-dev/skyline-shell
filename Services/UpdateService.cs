using System.Diagnostics;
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
    internal static Func<string, string, bool>? LaunchOverride;
    internal static bool? InstalledOverride;

    /// <summary>
    /// Downloads and installs by itself: an installed copy running with normal rights. With administrator rights the
    /// updater never touches files in the user-writable updates folder (a planted link could redirect an elevated
    /// delete or write), so it only opens the release page.
    /// </summary>
    public static bool CanSelfUpdate => IsInstalledCopy && (InstalledOverride.HasValue || !WindowActions.IsSelfElevated);

    /// <summary>Inno Setup's uninstall key for the installer's AppId.</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F2C6A1E-4B7D-4E59-9C3A-6D1F0B2E7A41}_is1";

    /// <summary>
    /// This copy was installed by the installer (it can update itself). A portable or developer copy only reports that
    /// an update exists and opens the release page.
    /// </summary>
    public static bool IsInstalledCopy
    {
        get
        {
            if (InstalledOverride is bool forced) return forced;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UninstallKey);
                string? location = (key?.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                string? here = Path.GetDirectoryName(Environment.ProcessPath)?.TrimEnd('\\');
                return location != null && here != null && location.Equals(here, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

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
            MemoryTrimmer.Schedule(3000); // the HTTPS/TLS stack touched memory: give the working set back, as after start
        }
    }

    private static void OnAvailable(UpdateManifest manifest, bool manual)
    {
        if (manual) return; // Preferences shows "Install now"
        if (CanSelfUpdate && (Automatic || manifest.IsRequiredFor(UpdateVersion.Current)))
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => _ = InstallAsync(manifest));
        else
            Prompt(manifest); // "Ask me", or a portable copy that cannot update itself
    }

    /// <summary>"Ask me": a small centred panel with the release notes, Install (or Download) and Later.</summary>
    private static void Prompt(UpdateManifest manifest)
    {
        string notes = manifest.NotesFor(UiLanguage());
        string message = $"Version {manifest.Version} is ready (you have {UpdateVersion.Current})." + (notes.Length > 0 ? "\n\n" + notes : "");
        string confirm = CanSelfUpdate ? "Install" : "Download";
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Interop.NativeMethods.GetCursorPos(out var pt);
            Views.PanelHost.Instance.OpenCentered("update", () => new Views.Panels.ConfirmPanel
            {
                DataContext = new ViewModels.ConfirmViewModel("Skyline Shell update", message, confirm, () => _ = InstallAsync(manifest)),
            }, pt.X, pt.Y);
        });
    }

    /// <summary>The Windows display language ("en", "ru", "uk"…) for the release notes.</summary>
    private static string UiLanguage()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
            return (key?.GetValue("LocaleName") as string)?.Split('-')[0].ToLowerInvariant() ?? "en";
        }
        catch
        {
            return "en";
        }
    }

    /// <summary>
    /// Downloads the installer, checks its size and SHA-256 against the signed manifest, then runs it silently and quits;
    /// the installer starts the new version. A portable or developer copy opens the release page instead.
    /// </summary>
    public static async Task InstallAsync(UpdateManifest manifest)
    {
        if (!manifest.IsNewerThan(UpdateVersion.Current) || _busy) return;
        if (!CanSelfUpdate)
        {
            // Portable copy, or running as administrator: the browser downloads it with normal rights instead.
            SystemActions.Open((manifest.NotesUrl ?? new Uri(ReleasesUrl)).ToString());
            return;
        }
        _busy = true;
        try
        {
            Set(UpdateState.Downloading, $"Downloading Skyline Shell {manifest.Version}…");
            string installer = await DownloadAsync(manifest);
            // Held open (read sharing only) from the hash check until the installer has started: no swap in between.
            using (var verified = UpdateVerifier.OpenVerified(installer, manifest))
            {
                if (verified is null)
                {
                    File.Delete(installer);
                    throw new UpdateException("The downloaded installer does not match the signed SHA-256, so it was deleted.");
                }
                UpdateHealth.BeginUpdate(manifest.Version, installer);
                string log = Path.Combine(UpdateHealth.UpdatesFolder, $"install-{manifest.Version}.log");
                DeleteIfPresent(log);
                string arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /SKYLINERESTART=1 /LOG=\"{log}\"";
                Log.Info($"Update: installing {manifest.Version} ({installer})");
                bool started = LaunchOverride?.Invoke(installer, arguments) ?? Launch(installer, arguments);
                if (!started) throw new UpdateException("The installer could not be started.");
            }
            Set(UpdateState.Downloading, $"Installing Skyline Shell {manifest.Version}…");
            if (LaunchOverride is null) App.Quit(); // the installer then starts the new version
        }
        catch (Exception ex)
        {
            Log.Info($"Update install failed: {ex.GetType().Name}: {ex.Message}");
            Set(UpdateState.Failed, ex is UpdateException ? ex.Message : "The update could not be downloaded.");
        }
        finally
        {
            _busy = false;
        }
    }

    private static async Task<string> DownloadAsync(UpdateManifest manifest)
    {
        var folder = Directory.CreateDirectory(UpdateHealth.UpdatesFolder);
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UpdateException("The updates folder is a link to somewhere else; not downloading into it.");
        string target = Path.Combine(UpdateHealth.UpdatesFolder, $"SkylineShell-Setup-{manifest.Version}.exe");
        string partial = target + ".partial";
        DeleteIfPresent(partial);
        DeleteIfPresent(target);
        if (FetchOverride != null)
        {
            await File.WriteAllBytesAsync(partial, await FetchOverride(manifest.InstallerUrl));
        }
        else
        {
            using var client = NewClient(TimeSpan.FromMinutes(10));
            using var response = await client.GetAsync(manifest.InstallerUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync();
            await using var file = File.Create(partial);
            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(chunk)) > 0)
            {
                total += read;
                if (total > manifest.Size) throw new UpdateException("The download is larger than the signed size.");
                await file.WriteAsync(chunk.AsMemory(0, read));
            }
        }
        File.Move(partial, target, overwrite: true);
        return target;
    }

    /// <summary>Removes a leftover file or link at <paramref name="path"/> (a link is removed itself, never followed).</summary>
    private static void DeleteIfPresent(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) File.Delete(path);
    }

    private static bool Launch(string installer, string arguments)
    {
        try
        {
            if (WindowActions.IsSelfElevated)
            {
                // Never run a file from a user-writable folder with administrator rights: start it through Explorer at
                // normal rights. The installer is per-user and needs no elevation.
                ShellLauncher.Open(installer, arguments);
                return true;
            }
            using var process = Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = false });
            return process != null;
        }
        catch (Exception ex)
        {
            Log.Error("Starting the update installer failed", ex);
            return false;
        }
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
