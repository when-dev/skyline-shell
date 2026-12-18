using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace SkylineShell.Services;

public sealed record MediaSource(string Id, string Name);

public enum RepeatMode
{
    None,
    Track,
    List,
}

/// <summary>
/// Now Playing through the Windows media session API (Spotify, browsers, VLC, …). Reference counted:
/// it exists only while Control Center, the Now Playing panel or the optional bar item needs it.
/// Every update is event driven (sessions, media properties, playback info, timeline).
/// </summary>
internal sealed class MediaService
{
    private static Task<MediaService?>? _creating;
    private static int _references;

    private readonly Dispatcher _dispatcher;
    private readonly SessionManager _manager;
    private Session? _session;
    private string? _preferredId;
    private string _trackKey = "";
    private int _loadVersion;

    private MediaService(SessionManager manager, Dispatcher dispatcher)
    {
        _manager = manager;
        _dispatcher = dispatcher;
        _manager.SessionsChanged += OnSessionsChanged;
        _manager.CurrentSessionChanged += OnSessionsChanged;
        SelectSession();
    }

    public static async Task<MediaService?> AcquireAsync()
    {
        _references++;
        _creating ??= CreateAsync();
        return await _creating;
    }

    public static void Release()
    {
        if (_references == 0 || --_references > 0) return;
        var creating = _creating;
        _creating = null;
        if (creating is { IsCompletedSuccessfully: true, Result: { } service }) service.Shutdown();
    }

    private static async Task<MediaService?> CreateAsync()
    {
        try
        {
            var manager = await SessionManager.RequestAsync();
            return new MediaService(manager, App.Current.Dispatcher);
        }
        catch (Exception ex)
        {
            Log.Error("Media session API is unavailable", ex);
            return null;
        }
    }

    public IReadOnlyList<MediaSource> Sources { get; private set; } = [];
    public string? SourceId { get; private set; }
    public bool HasSession => _session != null;
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public BitmapSource? Artwork { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool CanPlayPause { get; private set; }
    public bool CanNext { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanSeek { get; private set; }
    public bool CanShuffle { get; private set; }
    public bool Shuffle { get; private set; }
    public bool CanRepeat { get; private set; }
    public RepeatMode Repeat { get; private set; }
    public TimeSpan Duration { get; private set; }
    public double PlaybackRate { get; private set; } = 1;

    private TimeSpan _position;
    private DateTimeOffset _positionUpdated;

    /// <summary>Position extrapolated from the last timeline update while playing.</summary>
    public TimeSpan Position
    {
        get
        {
            if (!IsPlaying || _positionUpdated == default) return Clamp(_position);
            return Clamp(_position + TimeSpan.FromTicks((long)((DateTimeOffset.Now - _positionUpdated).Ticks * PlaybackRate)));
        }
    }

    /// <summary>Raised on the UI thread whenever anything changed.</summary>
    public event Action? Changed;

    public void SelectSource(string id)
    {
        _preferredId = id;
        SelectSession();
    }

    public Task PlayPauseAsync() => Do(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task NextAsync() => Do(s => s.TrySkipNextAsync().AsTask());
    public Task PreviousAsync() => Do(s => s.TrySkipPreviousAsync().AsTask());
    public Task SeekAsync(TimeSpan position) => Do(s => s.TryChangePlaybackPositionAsync(position.Ticks).AsTask());
    public Task ToggleShuffleAsync() => Do(s => s.TryChangeShuffleActiveAsync(!Shuffle).AsTask());

    public Task CycleRepeatAsync() => Do(s => s.TryChangeAutoRepeatModeAsync(Repeat switch
    {
        RepeatMode.None => MediaPlaybackAutoRepeatMode.List,
        RepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
        _ => MediaPlaybackAutoRepeatMode.None,
    }).AsTask());

    private async Task Do(Func<Session, Task<bool>> action)
    {
        if (_session is null) return;
        try
        {
            await action(_session);
        }
        catch (Exception ex)
        {
            Log.Error("Media command failed", ex);
        }
    }

    private void OnSessionsChanged(SessionManager sender, object args) => _dispatcher.BeginInvoke(SelectSession);

    private void SelectSession()
    {
        IReadOnlyList<Session> sessions;
        try
        {
            sessions = _manager.GetSessions();
        }
        catch
        {
            sessions = [];
        }
        Sources = sessions.Select(s => new MediaSource(s.SourceAppUserModelId, FriendlySource(s.SourceAppUserModelId))).ToList();
        var next = sessions.FirstOrDefault(s => s.SourceAppUserModelId == _preferredId) ?? _manager.GetCurrentSession() ?? sessions.FirstOrDefault();

        if (!ReferenceEquals(next, _session) && next?.SourceAppUserModelId != _session?.SourceAppUserModelId)
        {
            Detach();
            _session = next;
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _session.TimelinePropertiesChanged += OnTimelineChanged;
            }
            _trackKey = "";
            ReadPlayback();
            ReadTimeline();
            _ = ReadPropertiesAsync();
        }
        SourceId = _session?.SourceAppUserModelId;
        Changed?.Invoke();
    }

    private void OnMediaPropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) =>
        _dispatcher.BeginInvoke(() => _ = ReadPropertiesAsync());

    private void OnPlaybackInfoChanged(Session sender, PlaybackInfoChangedEventArgs args) =>
        _dispatcher.BeginInvoke(() =>
        {
            ReadPlayback();
            Changed?.Invoke();
        });

    private void OnTimelineChanged(Session sender, TimelinePropertiesChangedEventArgs args) =>
        _dispatcher.BeginInvoke(() =>
        {
            ReadTimeline();
            Changed?.Invoke();
        });

    private void ReadPlayback()
    {
        var info = _session?.GetPlaybackInfo();
        var controls = info?.Controls;
        IsPlaying = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        CanPlayPause = controls is { IsPlayPauseToggleEnabled: true } || controls is { IsPlayEnabled: true } || controls is { IsPauseEnabled: true };
        CanNext = controls?.IsNextEnabled == true;
        CanPrevious = controls?.IsPreviousEnabled == true;
        CanSeek = controls?.IsPlaybackPositionEnabled == true;
        CanShuffle = controls?.IsShuffleEnabled == true;
        Shuffle = info?.IsShuffleActive == true;
        CanRepeat = controls?.IsRepeatEnabled == true;
        Repeat = info?.AutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.Track => RepeatMode.Track,
            MediaPlaybackAutoRepeatMode.List => RepeatMode.List,
            _ => RepeatMode.None,
        };
        PlaybackRate = info?.PlaybackRate is double rate && rate > 0 ? rate : 1;
        if (!IsPlaying) _position = Position; // freeze extrapolation where it stopped
    }

    private void ReadTimeline()
    {
        var timeline = _session?.GetTimelineProperties();
        if (timeline is null)
        {
            Duration = TimeSpan.Zero;
            _position = TimeSpan.Zero;
            return;
        }
        Duration = timeline.EndTime - timeline.StartTime;
        _position = timeline.Position - timeline.StartTime;
        _positionUpdated = timeline.LastUpdatedTime;
    }

    private async Task ReadPropertiesAsync()
    {
        var session = _session;
        if (session is null)
        {
            Title = Artist = Album = "";
            SetArtwork(null);
            Changed?.Invoke();
            return;
        }
        int version = ++_loadVersion;
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (version != _loadVersion || !ReferenceEquals(session, _session)) return;
            Title = props?.Title ?? "";
            Artist = props?.Artist is { Length: > 0 } artist ? artist : props?.AlbumArtist ?? "";
            Album = props?.AlbumTitle ?? "";
            string key = $"{session.SourceAppUserModelId}|{Title}|{Artist}|{Album}";
            if (key != _trackKey)
            {
                // New track: release the old cover before loading the new one.
                _trackKey = key;
                SetArtwork(null);
                Changed?.Invoke();
                var art = props?.Thumbnail is { } thumbnail ? await LoadArtworkAsync(thumbnail) : null;
                if (version != _loadVersion) return;
                SetArtwork(art);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading media properties failed", ex);
        }
        Changed?.Invoke();
    }

    private static async Task<BitmapSource?> LoadArtworkAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var input = stream.AsStreamForRead();
            var memory = new MemoryStream();
            await input.CopyToAsync(memory);
            memory.Position = 0;
            return await Task.Run(() =>
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 192; // enough for the 96 px cover at 200 % scaling
                image.StreamSource = memory;
                image.EndInit();
                image.Freeze();
                memory.Dispose();
                return (BitmapSource)image;
            });
        }
        catch
        {
            return null;
        }
    }

    private void SetArtwork(BitmapSource? art) => Artwork = art;

    private TimeSpan Clamp(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : Duration > TimeSpan.Zero && value > Duration ? Duration : value;

    private void Detach()
    {
        if (_session is null) return;
        _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        _session.TimelinePropertiesChanged -= OnTimelineChanged;
        _session = null;
    }

    private void Shutdown()
    {
        _manager.SessionsChanged -= OnSessionsChanged;
        _manager.CurrentSessionChanged -= OnSessionsChanged;
        Detach();
        Artwork = null;
        Changed = null;
        MemoryTrimmer.Schedule();
    }

    internal static string FriendlySource(string id)
    {
        string lower = id.ToLowerInvariant();
        foreach (var (needle, name) in new[]
                 {
                     ("spotify", "Spotify"), ("brave", "Brave"), ("chrome", "Google Chrome"), ("msedge", "Microsoft Edge"),
                     ("firefox", "Firefox"), ("308046b0af4a39cb", "Firefox"), ("vlc", "VLC"), ("zunemusic", "Media Player"),
                     ("zunevideo", "Movies & TV"), ("yandex", "Yandex"), ("telegram", "Telegram"), ("opera", "Opera"),
                 })
        {
            if (lower.Contains(needle)) return name;
        }
        string name2 = id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(id) : id.Split('!', '_')[0].Split('.').Last();
        return name2.Length > 0 ? char.ToUpperInvariant(name2[0]) + name2[1..] : id;
    }
}
