namespace WindowsTools.Modules.Audio.Mixer;

/// <summary>
/// Represents an active per-application audio session.
/// </summary>
public sealed record AudioSessionInfo(
    string Id,
    string DisplayName,
    float Volume,
    bool IsMuted,
    bool IsPinned = false);

/// <summary>
/// Abstracts Core Audio per-app session enumeration and volume control.
/// </summary>
public interface IAudioSessionService
{
    Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(CancellationToken ct = default);
    Task SetVolumeAsync(string sessionId, float volume, CancellationToken ct = default);
    Task SetMuteAsync(string sessionId, bool isMuted, CancellationToken ct = default);
}

/// <summary>
/// Coordinates per-app volume, mute, pinning, custom ordering, and >100% boost (#49, #50).
/// </summary>
public sealed class VolumeMixerController
{
    public const float MaxBoostVolume = 2.0f;
    private readonly IAudioSessionService _service;
    private readonly HashSet<string> _pinnedIds = new(StringComparer.Ordinal);
    private readonly List<string> _customOrder = [];

    public VolumeMixerController(IAudioSessionService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public async Task<IReadOnlyList<AudioSessionInfo>> GetOrderedSessionsAsync(CancellationToken ct = default)
    {
        var sessions = await _service.GetSessionsAsync(ct).ConfigureAwait(false);
        return sessions
            .Select(s => s with { IsPinned = _pinnedIds.Contains(s.Id) })
            .OrderByDescending(s => s.IsPinned)
            .ThenBy(s =>
            {
                var idx = _customOrder.IndexOf(s.Id);
                return idx < 0 ? int.MaxValue : idx;
            })
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task SetVolumeAsync(string sessionId, float volume, CancellationToken ct = default) =>
        _service.SetVolumeAsync(sessionId, Math.Clamp(volume, 0f, MaxBoostVolume), ct);

    public Task SetMuteAsync(string sessionId, bool isMuted, CancellationToken ct = default) =>
        _service.SetMuteAsync(sessionId, isMuted, ct);

    public void TogglePin(string sessionId)
    {
        if (!_pinnedIds.Remove(sessionId))
        {
            _pinnedIds.Add(sessionId);
        }
    }

    public void SetCustomOrder(IEnumerable<string> orderedSessionIds)
    {
        _customOrder.Clear();
        _customOrder.AddRange(orderedSessionIds);
    }
}
