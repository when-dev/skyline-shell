using System.Runtime.InteropServices;
using System.Windows.Threading;
using SkylineShell.Interop;

namespace SkylineShell.Services;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Default output volume/mute and output device switching via Core Audio.
/// Volume changes arrive through IAudioEndpointVolumeCallback and device changes through
/// IMMNotificationClient; both are marshalled to the UI thread. Nothing polls.
/// </summary>
internal sealed class AudioService : IMMNotificationClient, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly VolumeCallback _volumeCallback;
    private readonly Guid _eventContext = Guid.NewGuid();
    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _volume;
    private bool _attachPending;

    public AudioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _volumeCallback = new VolumeCallback(this);
    }

    public bool Available => _volume != null;
    public float Volume { get; private set; }
    public bool Muted { get; private set; }
    public string? DefaultDeviceId { get; private set; }

    /// <summary>Volume or mute changed (from any source).</summary>
    public event Action? VolumeChanged;

    /// <summary>Devices were added/removed or the default changed.</summary>
    public event Action? DevicesChanged;

    public void Start()
    {
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            AttachDefault();
        }
        catch (Exception ex)
        {
            Log.Error("Core Audio is unavailable", ex);
        }
    }

    public void SetVolume(float level)
    {
        if (_volume is null) return;
        level = Math.Clamp(level, 0f, 1f);
        var context = _eventContext;
        _volume.SetMasterVolumeLevelScalar(level, ref context);
        if (level > 0 && Muted) _volume.SetMute(false, ref context);
        Volume = level;
        if (level > 0) Muted = false;
        VolumeChanged?.Invoke();
    }

    public void SetMuted(bool muted)
    {
        if (_volume is null) return;
        var context = _eventContext;
        _volume.SetMute(muted, ref context);
        Muted = muted;
        VolumeChanged?.Invoke();
    }

    public List<AudioDevice> GetOutputDevices()
    {
        var result = new List<AudioDevice>();
        if (_enumerator is null || _enumerator.EnumAudioEndpoints(EDataFlow.Render, CoreAudio.DEVICE_STATE_ACTIVE, out var collection) != 0)
            return result;
        try
        {
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0) continue;
                try
                {
                    device.GetId(out string id);
                    result.Add(new AudioDevice(id, GetName(device) ?? "Unknown device", id == DefaultDeviceId));
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
        return result.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public void SetDefaultDevice(string id)
    {
        IPolicyConfig? policy = null;
        try
        {
            policy = (IPolicyConfig)new PolicyConfigClientComObject();
            policy.SetDefaultEndpoint(id, ERole.Console);
            policy.SetDefaultEndpoint(id, ERole.Multimedia);
            policy.SetDefaultEndpoint(id, ERole.Communications);
        }
        catch (Exception ex)
        {
            Log.Error("Switching the output device failed", ex);
        }
        finally
        {
            if (policy != null) Marshal.ReleaseComObject(policy);
        }
    }

    private void AttachDefault()
    {
        _attachPending = false;
        Detach();
        if (_enumerator is null) return;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out var device) != 0)
            {
                DefaultDeviceId = null;
                VolumeChanged?.Invoke();
                return;
            }
            _device = device;
            device.GetId(out string id);
            DefaultDeviceId = id;
            var iid = CoreAudio.IID_IAudioEndpointVolume;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, CoreAudio.CLSCTX_ALL, IntPtr.Zero, out object instance));
            _volume = (IAudioEndpointVolume)instance;
            _volume.RegisterControlChangeNotify(_volumeCallback);
            _volume.GetMasterVolumeLevelScalar(out float level);
            _volume.GetMute(out bool muted);
            Volume = level;
            Muted = muted;
        }
        catch (Exception ex)
        {
            Log.Error("Attaching to the default audio device failed", ex);
            Detach();
        }
        VolumeChanged?.Invoke();
    }

    private void Detach()
    {
        if (_volume != null)
        {
            try { _volume.UnregisterControlChangeNotify(_volumeCallback); } catch { }
            Marshal.ReleaseComObject(_volume);
            _volume = null;
        }
        if (_device != null)
        {
            Marshal.ReleaseComObject(_device);
            _device = null;
        }
    }

    private static string? GetName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0) return null;
        try
        {
            var key = CoreAudio.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var value) != 0) return null;
            try
            {
                return value.VarType == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                CoreAudio.PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    // Called on a Core Audio worker thread.
    private void OnVolumeNotification(Guid context, bool muted, float level)
    {
        if (context == _eventContext) return; // our own change, UI already up to date
        _dispatcher.BeginInvoke(() =>
        {
            Volume = level;
            Muted = muted;
            VolumeChanged?.Invoke();
        });
    }

    private void ScheduleReattach()
    {
        if (_attachPending) return;
        _attachPending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            AttachDefault();
            DevicesChanged?.Invoke();
        });
    }

    int IMMNotificationClient.OnDeviceStateChanged(string deviceId, uint newState)
    {
        _dispatcher.BeginInvoke(() => DevicesChanged?.Invoke());
        return 0;
    }

    int IMMNotificationClient.OnDeviceAdded(string deviceId)
    {
        _dispatcher.BeginInvoke(() => DevicesChanged?.Invoke());
        return 0;
    }

    int IMMNotificationClient.OnDeviceRemoved(string deviceId)
    {
        _dispatcher.BeginInvoke(() => DevicesChanged?.Invoke());
        return 0;
    }

    int IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
    {
        if (flow == EDataFlow.Render && role == ERole.Multimedia) ScheduleReattach();
        return 0;
    }

    // Fires very often (levels, formats); deliberately ignored.
    int IMMNotificationClient.OnPropertyValueChanged(string deviceId, PropertyKey key) => 0;

    public void Dispose()
    {
        if (_enumerator != null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
            Detach();
            Marshal.ReleaseComObject(_enumerator);
            _enumerator = null;
        }
    }

    private sealed class VolumeCallback(AudioService owner) : IAudioEndpointVolumeCallback
    {
        // AUDIO_VOLUME_NOTIFICATION_DATA: GUID guidEventContext; BOOL bMuted; float fMasterVolume; ...
        public int OnNotify(IntPtr data)
        {
            var context = Marshal.PtrToStructure<Guid>(data);
            bool muted = Marshal.ReadInt32(data, 16) != 0;
            float level = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
            owner.OnVolumeNotification(context, muted, level);
            return 0;
        }
    }
}
