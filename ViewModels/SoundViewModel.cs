using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

public sealed class AudioDeviceItem(SoundViewModel owner, AudioDevice device)
{
    public string Name { get; } = device.Name;
    public bool IsDefault { get; } = device.IsDefault;
    public ICommand SelectCommand { get; } = new RelayCommand(() => owner.Select(device.Id));
}

public sealed class SoundViewModel : ObservableObject, IDisposable
{
    private readonly AudioService _audio = App.Audio;
    private double _volume;
    private bool _muted;
    private IReadOnlyList<AudioDeviceItem> _devices = [];
    private bool _updating;

    public SoundViewModel()
    {
        MuteCommand = new RelayCommand(() => _audio.SetMuted(!_audio.Muted));
        SettingsCommand = new RelayCommand(() =>
        {
            PanelHost.Instance.Close();
            SystemActions.OpenSettings("sound");
        });
        _audio.VolumeChanged += OnVolumeChanged;
        _audio.DevicesChanged += LoadDevices;
        OnVolumeChanged();
        LoadDevices();
    }

    public bool Available => _audio.Available;

    /// <summary>0–100.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            if (!Set(ref _volume, value) || _updating) return;
            _audio.SetVolume((float)(value / 100.0));
        }
    }

    public bool Muted
    {
        get => _muted;
        private set => Set(ref _muted, value);
    }

    public string VolumeGlyph => BarViewModel.VolumeGlyphFor(_audio);

    public IReadOnlyList<AudioDeviceItem> Devices
    {
        get => _devices;
        private set => Set(ref _devices, value);
    }

    public ICommand MuteCommand { get; }
    public ICommand SettingsCommand { get; }

    internal void Select(string id)
    {
        _audio.SetDefaultDevice(id);
        // OnDefaultDeviceChanged will refresh the list; nothing else to do.
    }

    private void OnVolumeChanged()
    {
        _updating = true;
        Volume = Math.Round(_audio.Volume * 100);
        _updating = false;
        Muted = _audio.Muted;
        OnPropertyChanged(nameof(VolumeGlyph));
        OnPropertyChanged(nameof(Available));
    }

    private void LoadDevices() => Devices = _audio.GetOutputDevices().Select(d => new AudioDeviceItem(this, d)).ToList();

    public void Dispose()
    {
        _audio.VolumeChanged -= OnVolumeChanged;
        _audio.DevicesChanged -= LoadDevices;
    }
}
