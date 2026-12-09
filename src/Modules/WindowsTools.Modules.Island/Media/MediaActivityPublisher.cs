using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Publishes active system media playback to <see cref="IActivityHub"/> and coordinates source switching and commands.
/// </summary>
public sealed class MediaActivityPublisher : IDisposable
{
    internal const string ActivityId = "media";
    internal const string ModuleId = "island";

    private static readonly TimeSpan _defaultPauseGracePeriod = TimeSpan.FromMinutes(2);

    private readonly IActivityHub _activityHub;
    private readonly IMediaSessionSource _sessionSource;
    private readonly Func<MediaActivityPublisher, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pauseGracePeriod;
    private readonly object _sync = new();
    private readonly Lock _hubSync = new();

    private IDisposable? _registration;
    private ITimer? _pauseGraceTimer;
    private DateTimeOffset? _pauseGraceExpiresUtc;
    private string? _selectedSourceId;
    private MediaTrackInfo[] _availableSessions = [];
    private MediaTrackInfo? _currentTrack;
    private string? _lastPublishedSignature;
    private bool _disposed;

    /// <inheritdoc/>
    public MediaActivityPublisher(
        IActivityHub activityHub,
        IMediaSessionSource sessionSource,
        Func<MediaActivityPublisher, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null,
        TimeSpan? pauseGracePeriod = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        ArgumentNullException.ThrowIfNull(sessionSource);

        _activityHub = activityHub;
        _sessionSource = sessionSource;
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pauseGracePeriod = pauseGracePeriod ?? _defaultPauseGracePeriod;

        _sessionSource.SessionsChanged += OnSessionsChanged;
        Refresh();
    }

    /// <summary>
    /// Raised whenever <see cref="CurrentTrack"/> or <see cref="AvailableSessions"/> changes.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Gets the currently selected active media track, or <c>null</c> when nothing is playing.
    /// </summary>
    public MediaTrackInfo? CurrentTrack
    {
        get
        {
            lock (_sync)
            {
                return _currentTrack;
            }
        }
    }

    /// <summary>
    /// Gets all sessions available for source switching while playback is active.
    /// </summary>
    public IReadOnlyList<MediaTrackInfo> AvailableSessions
    {
        get
        {
            lock (_sync)
            {
                return _availableSessions;
            }
        }
    }

    /// <summary>
    /// Selects a specific media source by its <see cref="MediaTrackInfo.SourceId"/>.
    /// </summary>
    public void SelectSource(string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _selectedSourceId = sourceId;
        }

        Refresh();
    }

    /// <summary>
    /// Cycles selection to the next available media source.
    /// </summary>
    public void SelectNextSource()
    {
        string? nextSourceId = null;

        lock (_sync)
        {
            if (_disposed || _availableSessions.Length <= 1)
            {
                return;
            }

            var currentIndex = -1;
            for (var i = 0; i < _availableSessions.Length; i++)
            {
                if (string.Equals(_availableSessions[i].SourceId, _currentTrack?.SourceId, StringComparison.Ordinal))
                {
                    currentIndex = i;
                    break;
                }
            }

            var nextIndex = (currentIndex + 1) % _availableSessions.Length;
            nextSourceId = _availableSessions[nextIndex].SourceId;
            _selectedSourceId = nextSourceId;
        }

        if (nextSourceId is not null)
        {
            Refresh();
        }
    }

    /// <inheritdoc/>
    public Task TogglePlayPauseAsync(CancellationToken ct = default)
    {
        var track = CurrentTrack;
        return track is null
            ? Task.CompletedTask
            : _sessionSource.TogglePlayPauseAsync(track.SourceId, ct);
    }

    /// <inheritdoc/>
    public Task NextAsync(CancellationToken ct = default)
    {
        var track = CurrentTrack;
        return track is null
            ? Task.CompletedTask
            : _sessionSource.NextAsync(track.SourceId, ct);
    }

    /// <inheritdoc/>
    public Task PreviousAsync(CancellationToken ct = default)
    {
        var track = CurrentTrack;
        return track is null
            ? Task.CompletedTask
            : _sessionSource.PreviousAsync(track.SourceId, ct);
    }

    /// <inheritdoc/>
    public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        var track = CurrentTrack;
        return track is null || !track.CanSeek
            ? Task.CompletedTask
            : _sessionSource.SeekAsync(track.SourceId, position, ct);
    }

    /// <summary>
    /// Re-evaluates active media sessions and updates the <see cref="IActivityHub"/> registration.
    /// </summary>
    public void Refresh()
    {
        IReadOnlyList<MediaTrackInfo> snapshot;
        try
        {
            snapshot = _sessionSource.GetSessions();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        var hasAnyPlaying = false;
        var candidates = new List<MediaTrackInfo>(snapshot.Count);
        foreach (var item in snapshot)
        {
            if (item.PlaybackState == MediaPlaybackState.Playing)
            {
                hasAnyPlaying = true;
            }

            if (item.PlaybackState == MediaPlaybackState.Playing ||
                (item.PlaybackState == MediaPlaybackState.Paused && !string.IsNullOrWhiteSpace(item.Title)))
            {
                candidates.Add(item);
            }
        }

        MediaTrackInfo? chosen = null;
        IDisposable? registrationToDispose = null;
        ITimer? timerToDispose = null;
        ActivityDescriptor? descriptorToPublish = null;
        var shouldUpdateRegistration = false;
        var shouldClearHub = false;
        var now = _timeProvider.GetUtcNow();

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var keepPausedSession = false;
            if (hasAnyPlaying)
            {
                _pauseGraceExpiresUtc = null;
                timerToDispose = _pauseGraceTimer;
                _pauseGraceTimer = null;
            }
            else if (_currentTrack is not null && candidates.Count > 0)
            {
                _pauseGraceExpiresUtc ??= now + _pauseGracePeriod;
                var remainingGrace = _pauseGraceExpiresUtc.Value - now;
                if (remainingGrace > TimeSpan.Zero)
                {
                    keepPausedSession = true;
                    _pauseGraceTimer ??= _timeProvider.CreateTimer(
                        static state => ((MediaActivityPublisher)state!).Refresh(),
                        this,
                        remainingGrace,
                        Timeout.InfiniteTimeSpan);
                }
            }

            if ((!hasAnyPlaying && !keepPausedSession) || candidates.Count == 0)
            {
                _availableSessions = [];
                _currentTrack = null;
                _selectedSourceId = null;
                _lastPublishedSignature = null;
                _pauseGraceExpiresUtc = null;
                timerToDispose ??= _pauseGraceTimer;
                _pauseGraceTimer = null;
                registrationToDispose = _registration;
                _registration = null;
                shouldClearHub = true;
            }
            else
            {
                _availableSessions = [.. candidates];

                if (_selectedSourceId is not null)
                {
                    chosen = candidates.FirstOrDefault(
                        c => string.Equals(c.SourceId, _selectedSourceId, StringComparison.Ordinal));
                }

                chosen ??= candidates.FirstOrDefault(c => c.PlaybackState == MediaPlaybackState.Playing)
                           ?? candidates[0];

                _selectedSourceId = chosen.SourceId;
                _currentTrack = chosen;

                var title = string.IsNullOrWhiteSpace(chosen.Title)
                    ? chosen.SourceDisplayName
                    : chosen.Title;
                var subtitle = BuildSubtitle(chosen);
                var signature = $"{chosen.SourceId}|{title}|{subtitle}|{chosen.PlaybackState}|{candidates.Count}";

                if (_registration is null || !string.Equals(signature, _lastPublishedSignature, StringComparison.Ordinal))
                {
                    _lastPublishedSignature = signature;
                    descriptorToPublish = new ActivityDescriptor(
                        Id: ActivityId,
                        ModuleId: ModuleId,
                        Title: title,
                        Subtitle: subtitle,
                        IconGlyph: "\uE8D6",
                        Priority: ActivityPriority.Low,
                        State: ActivityState.Active,
                        CreateExpandedContent: _expandedContentFactory is null
                            ? null
                            : () => _expandedContentFactory(this));
                    shouldUpdateRegistration = _registration is not null;
                }
            }
        }

        timerToDispose?.Dispose();

        lock (_hubSync)
        {
            if (shouldClearHub)
            {
                registrationToDispose?.Dispose();
                _activityHub.Remove(ModuleId, ActivityId);
            }
            else if (descriptorToPublish is not null)
            {
                if (shouldUpdateRegistration)
                {
                    _ = _activityHub.TryUpdate(descriptorToPublish);
                }
                else
                {
                    var handle = _activityHub.Publish(descriptorToPublish);
                    lock (_sync)
                    {
                        if (_disposed || _currentTrack is null)
                        {
                            handle.Dispose();
                            _activityHub.Remove(ModuleId, ActivityId);
                        }
                        else
                        {
                            _registration = handle;
                        }
                    }
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        IDisposable? registrationToDispose;
        ITimer? timerToDispose;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _availableSessions = [];
            _currentTrack = null;
            _selectedSourceId = null;
            _lastPublishedSignature = null;
            _pauseGraceExpiresUtc = null;
            timerToDispose = _pauseGraceTimer;
            _pauseGraceTimer = null;
            registrationToDispose = _registration;
            _registration = null;
        }

        _sessionSource.SessionsChanged -= OnSessionsChanged;
        timerToDispose?.Dispose();
        lock (_hubSync)
        {
            registrationToDispose?.Dispose();
            _activityHub.Remove(ModuleId, ActivityId);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSessionsChanged(object? sender, EventArgs e)
    {
        Refresh();
    }

    private static string BuildSubtitle(MediaTrackInfo track)
    {
        var artist = string.IsNullOrWhiteSpace(track.Artist)
            ? IslandStrings.Get("Island_Media_UnknownArtist", track.SourceDisplayName)
            : track.Artist;

        if (string.IsNullOrWhiteSpace(track.SourceDisplayName) ||
            string.Equals(artist, track.SourceDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return artist;
        }

        return $"{artist} · {track.SourceDisplayName}";
    }
}
