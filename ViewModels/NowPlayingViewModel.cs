using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkylineShell.Services;

namespace SkylineShell.ViewModels;

/// <summary>
/// Now Playing for the Control Center tile, the expanded panel and the optional bar item.
/// The progress timer only runs while a progress-showing view is open and something is playing.
/// </summary>
public sealed class NowPlayingViewModel : ObservableObject, IDisposable
{
    private readonly bool _trackProgress;
    private readonly DispatcherTimer? _progress;
    private readonly DispatcherTimer _seekDebounce;
    private MediaService? _media;
    private bool _disposed;
    private bool _updatingPosition;
    private double _position;
    private double _pendingSeek;

    public NowPlayingViewModel(bool trackProgress)
    {
        _trackProgress = trackProgress;
        if (trackProgress)
        {
            _progress = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _progress.Tick += (_, _) => UpdatePosition();
        }
        _seekDebounce = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(180) };
        _seekDebounce.Tick += async (_, _) =>
        {
            _seekDebounce.Stop();
            if (_media != null) await _media.SeekAsync(TimeSpan.FromSeconds(_pendingSeek));
        };

        PlayPauseCommand = new RelayCommand(async () => { if (_media != null) await _media.PlayPauseAsync(); });
        NextCommand = new RelayCommand(async () => { if (_media != null) await _media.NextAsync(); });
        PreviousCommand = new RelayCommand(async () => { if (_media != null) await _media.PreviousAsync(); });
        ShuffleCommand = new RelayCommand(async () => { if (_media != null) await _media.ToggleShuffleAsync(); });
        RepeatCommand = new RelayCommand(async () => { if (_media != null) await _media.CycleRepeatAsync(); });
        SelectSourceCommand = new RelayCommand(p => { if (p is MediaSource s) _media?.SelectSource(s.Id); });
        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        var media = await MediaService.AcquireAsync();
        if (_disposed)
        {
            MediaService.Release();
            return;
        }
        _media = media;
        if (_media is null)
        {
            Available = false;
            OnPropertyChanged(nameof(Available));
            return;
        }
        _media.Changed += Refresh;
        Refresh();
    }

    public bool Available { get; private set; } = true;
    public bool HasSession => _media?.HasSession == true;
    public string Title => HasSession && _media!.Title.Length > 0 ? _media.Title : "Not Playing";
    public string Artist => _media?.Artist ?? "";
    public string Album => _media?.Album ?? "";
    public string Subtitle => string.Join(" — ", new[] { Artist, Album }.Where(s => s.Length > 0));
    public string BarText => HasSession ? (Artist.Length > 0 ? $"{Artist} – {Title}" : Title) : "";
    public ImageSource? Artwork => _media?.Artwork;
    public bool HasArtwork => Artwork != null;
    public bool IsPlaying => _media?.IsPlaying == true;
    public string PlayPauseGlyph => IsPlaying ? "" : "";
    public bool CanPlayPause => _media?.CanPlayPause == true;
    public bool CanNext => _media?.CanNext == true;
    public bool CanPrevious => _media?.CanPrevious == true;
    public bool CanSeek => _media?.CanSeek == true && Duration > 0;
    public bool CanShuffle => _media?.CanShuffle == true;
    public bool Shuffle => _media?.Shuffle == true;
    public bool CanRepeat => _media?.CanRepeat == true;
    public bool RepeatActive => _media?.Repeat is RepeatMode.List or RepeatMode.Track;
    public string RepeatGlyph => _media?.Repeat == RepeatMode.Track ? "" : "";
    public string SourceName => _media?.Sources.FirstOrDefault(s => s.Id == _media.SourceId)?.Name ?? "";
    public IReadOnlyList<MediaSource> Sources => _media?.Sources ?? [];
    public bool HasMultipleSources => Sources.Count > 1;
    public string? SelectedSourceId => _media?.SourceId;
    public double Duration => _media?.Duration.TotalSeconds ?? 0;
    public bool HasTimeline => Duration > 0;
    public string ElapsedText => Format(_position);
    public string TotalText => Format(Duration);

    /// <summary>Seconds; setting it (from the slider) seeks.</summary>
    public double Position
    {
        get => _position;
        set
        {
            if (!Set(ref _position, value)) return;
            OnPropertyChanged(nameof(ElapsedText));
            if (_updatingPosition || !CanSeek) return;
            _pendingSeek = value;
            _seekDebounce.Stop();
            _seekDebounce.Start();
        }
    }

    public ICommand PlayPauseCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand ShuffleCommand { get; }
    public ICommand RepeatCommand { get; }
    public ICommand SelectSourceCommand { get; }

    private void Refresh()
    {
        if (_disposed) return;
        OnPropertyChanged(string.Empty); // everything may have changed
        UpdatePosition();
        if (_progress is null) return;
        if (IsPlaying && HasTimeline) _progress.Start();
        else _progress.Stop();
    }

    private void UpdatePosition()
    {
        if (_media is null || _seekDebounce.IsEnabled) return;
        _updatingPosition = true;
        Position = _media.Position.TotalSeconds;
        _updatingPosition = false;
    }

    private static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _progress?.Stop();
        _seekDebounce.Stop();
        if (_media != null)
        {
            _media.Changed -= Refresh;
            _media = null;
            MediaService.Release();
        }
    }
}
