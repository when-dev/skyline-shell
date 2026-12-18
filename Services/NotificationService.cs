using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace SkylineShell.Services;

/// <summary>One notification from another app, as Skyline Shell shows it.</summary>
public sealed class AppNotification
{
    public required uint Id { get; init; }
    public required string AppName { get; init; }
    public required string Aumid { get; init; }
    public required string Title { get; init; }
    public required string Body { get; init; }
    public required DateTime Time { get; init; }

    /// <summary>The sending app, for the icon converter.</summary>
    public string IconPath => @"shell:AppsFolder\" + Aumid;

    public string TimeText => (DateTime.Now - Time).TotalMinutes < 1 ? "now" : Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM HH:mm");
}

/// <summary>
/// macOS-style notifications: Skyline Shell reads the Windows notification centre (UserNotificationListener) and shows every
/// app's notifications as its own banners and in a list under the clock; Windows' own banners are switched off while it
/// does (<see cref="NotificationBannerSettings"/>). Event driven: NotificationChanged where Windows delivers it (packaged
/// apps only), else the shell's WNF notification signal (<see cref="Interop.WnfWatcher"/>); the centre itself, which
/// costs about 40 ms to read, is read only when that signal changes.
/// </summary>
internal sealed class NotificationService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly HashSet<uint> _known = [];
    private UserNotificationListener? _listener;
    private DispatcherTimer? _poll;
    private Interop.WnfWatcher? _wnf;
    private uint _stamp;
    private bool _running, _reading, _again;

    public NotificationService(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <summary>Newest first, at most 30, mirrors the notification centre.</summary>
    public ObservableCollection<AppNotification> Recent { get; } = [];

    /// <summary>A notification that arrived while Skyline Shell was running (the banners show it).</summary>
    public event Action<AppNotification>? Arrived;

    public UserNotificationListenerAccessStatus Access { get; private set; } = UserNotificationListenerAccessStatus.Unspecified;

    public bool IsRunning => _running;

    public async void Start()
    {
        if (_running) return;
        _running = true;
        try
        {
            _listener = UserNotificationListener.Current;
            Access = await _listener.RequestAccessAsync();
            if (!_running) return;
            if (Access != UserNotificationListenerAccessStatus.Allowed)
            {
                Log.Info($"Notifications: access {Access} (Settings > Privacy & security > Notifications)");
                return;
            }
            NotificationBannerSettings.TakeOverAll();
            await ReadAsync(announce: false); // what is already in the centre is listed, not announced
            try
            {
                _listener.NotificationChanged += OnChanged; // packaged apps only
                Log.Info("Notifications: listening (NotificationChanged)");
                return;
            }
            catch
            {
                // a plain desktop app: Windows does not deliver this event
            }
            // The shell's notification signal (WNF): read the centre only when it changes. No cost while nothing arrives.
            _wnf = Interop.WnfWatcher.Subscribe(Interop.WnfWatcher.ShellNotifications, () => _dispatcher.BeginInvoke(() => _ = ReadAsync(announce: true)));
            if (_wnf != null)
            {
                Log.Info("Notifications: listening (shell notification signal)");
                return;
            }
            // Last resort: compare the signal's counter once a second (one system call) and read only when it moved.
            _stamp = Interop.WnfWatcher.ChangeStamp(Interop.WnfWatcher.ShellNotifications);
            _poll = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
            {
                uint stamp = Interop.WnfWatcher.ChangeStamp(Interop.WnfWatcher.ShellNotifications);
                if (stamp == _stamp) return;
                _stamp = stamp;
                _ = ReadAsync(announce: true);
            }, _dispatcher);
            _poll.Start();
            Log.Info("Notifications: listening (checking the shell notification counter every second)");
        }
        catch (Exception ex)
        {
            Log.Error("Notifications: starting the listener failed", ex);
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        try
        {
            if (_listener != null) _listener.NotificationChanged -= OnChanged;
        }
        catch
        {
            // never subscribed
        }
        _poll?.Stop();
        _poll = null;
        _wnf?.Dispose();
        _wnf = null;
        _known.Clear();
        Recent.Clear();
        NotificationBannerSettings.RestoreNow();
        Log.Info("Notifications: stopped; Windows banners are back");
    }

    public void Dispose() => Stop();

    private void OnChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args) =>
        _dispatcher.BeginInvoke(() => _ = ReadAsync(announce: true));

    /// <summary>Compares the centre with what Skyline Shell knows: new ones are announced, removed ones leave the list.</summary>
    private async Task ReadAsync(bool announce)
    {
        if (_listener is null || !_running) return;
        if (_reading)
        {
            _again = true;
            return;
        }
        _reading = true;
        try
        {
            do
            {
                _again = false;
                var all = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
                if (!_running) return;
                var ids = new HashSet<uint>(all.Select(n => n.Id));
                foreach (var gone in Recent.Where(n => !ids.Contains(n.Id)).ToList()) Recent.Remove(gone);
                _known.IntersectWith(ids);
                foreach (var n in all.OrderBy(n => n.CreationTime))
                {
                    if (!_known.Add(n.Id)) continue;
                    if (Convert(n) is not { } item) continue;
                    NotificationBannerSettings.TakeOver(item.Aumid); // a new app: Windows showed its banner once, never again
                    Recent.Insert(0, item);
                    while (Recent.Count > 30) Recent.RemoveAt(Recent.Count - 1);
                    if (announce)
                    {
                        Log.Trace($"Notification from {item.AppName}: {item.Title}");
                        Arrived?.Invoke(item);
                    }
                }
            } while (_again && _running);
        }
        catch (Exception ex)
        {
            Log.Error("Notifications: reading the notification centre failed", ex);
        }
        finally
        {
            _reading = false;
        }
    }

    private static AppNotification? Convert(UserNotification n)
    {
        try
        {
            var binding = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? [];
            string app = n.AppInfo.DisplayInfo.DisplayName;
            return new AppNotification
            {
                Id = n.Id,
                AppName = string.IsNullOrWhiteSpace(app) ? "Notification" : app,
                Aumid = n.AppInfo.AppUserModelId ?? "",
                Title = texts.FirstOrDefault() ?? app,
                Body = string.Join("\n", texts.Skip(1)),
                Time = n.CreationTime.LocalDateTime,
            };
        }
        catch (Exception ex)
        {
            Log.Trace($"Notifications: unreadable notification {n.Id}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Removes one notification from the Windows notification centre (and Skyline Shell's list).</summary>
    public void Remove(AppNotification item)
    {
        try
        {
            _listener?.RemoveNotification(item.Id);
        }
        catch (Exception ex)
        {
            Log.Trace($"Notifications: removing {item.Id} failed: {ex.Message}");
        }
        Recent.Remove(item);
    }

    /// <summary>
    /// Clears the list and the notification centre. One by one: ClearNotifications fails for a desktop app
    /// (0x80070490), RemoveNotification works.
    /// </summary>
    public void ClearAll()
    {
        foreach (var item in Recent.ToList())
        {
            try
            {
                _listener?.RemoveNotification(item.Id);
            }
            catch (Exception ex)
            {
                Log.Trace($"Notifications: removing {item.Id} failed: {ex.Message}");
            }
        }
        Recent.Clear();
    }

    /// <summary>Opens the app that sent the notification: its window comes forward, or it starts (same logic as quick launch).</summary>
    public static void OpenApp(AppNotification item)
    {
        if (item.Aumid.Length == 0) return;
        LaunchService.Launch(new LauncherItem { Name = item.AppName, Command = @"shell:AppsFolder\" + item.Aumid }, forceNew: false);
    }
}

/// <summary>
/// Whether Windows lets apps show notifications at all. Debloat and privacy tools often switch them off with policies
/// (NoToastApplicationNotification, DisableNotificationCenter); then no app, and so not Skyline Shell either, receives any.
/// </summary>
internal static class NotificationAccess
{
    private const string UserPolicy = @"Software\Policies\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string ExplorerPolicy = @"Software\Policies\Microsoft\Windows\Explorer";

    public static bool IsBlocked
    {
        get
        {
            try
            {
                using var push = Registry.CurrentUser.OpenSubKey(UserPolicy);
                using var userExplorer = Registry.CurrentUser.OpenSubKey(ExplorerPolicy);
                using var machineExplorer = Registry.LocalMachine.OpenSubKey(ExplorerPolicy);
                using var toasts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications");
                return push?.GetValue("NoToastApplicationNotification") is 1
                       || userExplorer?.GetValue("DisableNotificationCenter") is 1
                       || machineExplorer?.GetValue("DisableNotificationCenter") is 1
                       || toasts?.GetValue("ToastEnabled") is 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Lifts the block: the per-user values directly, the machine-wide policy and a restart of the notification services
    /// through one UAC prompt. Returns false when the prompt was declined or something failed.
    /// </summary>
    public static bool TurnOn()
    {
        try
        {
            using (var push = Registry.CurrentUser.CreateSubKey(UserPolicy))
            {
                push.DeleteValue("NoToastApplicationNotification", false);
                push.DeleteValue("NoTileApplicationNotification", false);
            }
            using (var explorer = Registry.CurrentUser.CreateSubKey(ExplorerPolicy)) explorer.DeleteValue("DisableNotificationCenter", false);
            using (var toasts = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications")) toasts.SetValue("ToastEnabled", 1, RegistryValueKind.DWord);
            using (var global = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings"))
                global.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", 1, RegistryValueKind.DWord);
            const string script = "Remove-ItemProperty 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\Explorer' -Name DisableNotificationCenter -ErrorAction SilentlyContinue; " +
                                  "Get-Service | Where-Object { $_.Name -like 'WpnUserService*' -or $_.Name -eq 'WpnService' } | Restart-Service -Force -ErrorAction SilentlyContinue";
            var info = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{script}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(info);
            process?.WaitForExit(30000);
            Log.Info("Notifications: Windows notifications turned on");
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("Notifications: the UAC prompt was declined");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Notifications: turning Windows notifications on failed", ex);
            return false;
        }
    }
}
