namespace WindowsTools.Modules.Audio.Devices;

/// <summary>
/// Represents an audio output or input device.
/// </summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>
/// Abstracts enumerating and switching audio endpoints.
/// </summary>
public interface IAudioDeviceService
{
    Task<IReadOnlyList<AudioDeviceInfo>> GetOutputDevicesAsync(CancellationToken ct = default);
    Task SetDefaultOutputDeviceAsync(string deviceId, CancellationToken ct = default);
    Task<bool> IsMicrophoneMutedAsync(CancellationToken ct = default);
    Task SetMicrophoneMutedAsync(bool isMuted, CancellationToken ct = default);
}

/// <summary>
/// Cycles between audio output devices (#51).
/// </summary>
public sealed class OutputSwitcherController
{
    private readonly IAudioDeviceService _service;

    public OutputSwitcherController(IAudioDeviceService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public async Task<AudioDeviceInfo?> CycleNextAsync(CancellationToken ct = default)
    {
        var devices = await _service.GetOutputDevicesAsync(ct).ConfigureAwait(false);
        if (devices.Count == 0)
        {
            return null;
        }

        var currentIdx = -1;
        for (var i = 0; i < devices.Count; i++)
        {
            if (devices[i].IsDefault)
            {
                currentIdx = i;
                break;
            }
        }

        var next = devices[(currentIdx + 1) % devices.Count];
        await _service.SetDefaultOutputDeviceAsync(next.Id, ct).ConfigureAwait(false);
        return next;
    }
}

/// <summary>
/// Selects the highest-priority available output device (#52).
/// </summary>
public sealed class DevicePriorityController
{
    private readonly IAudioDeviceService _service;
    private readonly List<string> _priorityIds = [];

    public DevicePriorityController(IAudioDeviceService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public void SetPriorityOrder(IEnumerable<string> deviceIds)
    {
        _priorityIds.Clear();
        _priorityIds.AddRange(deviceIds);
    }

    public async Task<AudioDeviceInfo?> ApplyHighestPriorityAsync(CancellationToken ct = default)
    {
        var devices = await _service.GetOutputDevicesAsync(ct).ConfigureAwait(false);
        foreach (var id in _priorityIds)
        {
            var match = devices.FirstOrDefault(d => d.Id == id);
            if (match is not null)
            {
                await _service.SetDefaultOutputDeviceAsync(match.Id, ct).ConfigureAwait(false);
                return match;
            }
        }

        return null;
    }
}

/// <summary>
/// Global microphone mute controller (#53).
/// </summary>
public sealed class MicrophoneMuteController
{
    private readonly IAudioDeviceService _service;

    public MicrophoneMuteController(IAudioDeviceService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public async Task<bool> ToggleMuteAsync(CancellationToken ct = default)
    {
        var current = await _service.IsMicrophoneMutedAsync(ct).ConfigureAwait(false);
        var next = !current;
        await _service.SetMicrophoneMutedAsync(next, ct).ConfigureAwait(false);
        return next;
    }
}

/// <summary>
/// Blocks unwanted media-key app launches when enabled (#54).
/// </summary>
public sealed class MediaKeyBlockerController
{
    public bool IsEnabled { get; set; }

    public bool ShouldBlockMediaLaunchKey(int virtualKeyCode)
    {
        if (!IsEnabled)
        {
            return false;
        }

        // VK_LAUNCH_MEDIA_SELECT = 0xB5, VK_MEDIA_PLAY_PAUSE = 0xB3
        return virtualKeyCode is 0xB5 or 0xB3;
    }
}
