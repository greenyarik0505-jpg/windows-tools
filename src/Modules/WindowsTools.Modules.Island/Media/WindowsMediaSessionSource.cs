using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Observes Windows Global System Media Transport Controls (SMTC) sessions without polling.
/// </summary>
public sealed partial class WindowsMediaSessionSource : IMediaSessionSource
{
    private const int _maxThumbnailBytes = 2 * 1024 * 1024;

    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _sessionsLock = new();
    private readonly Dictionary<string, TrackedSession> _tracked = new(StringComparer.Ordinal);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private CancellationTokenSource? _lifetimeCts;
    private IReadOnlyList<MediaTrackInfo> _snapshot = [];
    private bool _disposed;

    /// <inheritdoc/>
    public WindowsMediaSessionSource(ILogger? logger = null)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public event EventHandler? SessionsChanged;

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken ct)
    {
        await Task.Yield();
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || _manager is not null)
            {
                return;
            }

            GlobalSystemMediaTransportControlsSessionManager? manager = null;
            Exception? lastError = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct)
                        .ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
                {
                    lastError = ex;
                    if (attempt < 2)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), ct).ConfigureAwait(false);
                    }
                }
            }

            if (manager is null)
            {
                if (lastError is not null && _logger is not null)
                {
                    LogManagerInitFailed(_logger, lastError);
                }

                return;
            }

            _lifetimeCts?.Dispose();
            _lifetimeCts = new CancellationTokenSource();
            manager.SessionsChanged += OnManagerSessionsChanged;
            manager.CurrentSessionChanged += OnManagerSessionsChanged;
            _manager = manager;

            SyncSessionsLocked(manager);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        await RefreshAllSessionsAsync(onlyMissingMetadata: false).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken ct)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StopCore();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrackInfo> GetSessions()
    {
        lock (_sessionsLock)
        {
            return _snapshot;
        }
    }

    /// <inheritdoc/>
    public async Task TogglePlayPauseAsync(string sourceId, CancellationToken ct)
    {
        var session = FindRawSession(sourceId);
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryTogglePlayPauseAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or OperationCanceledException)
        {
            if (_logger is not null)
            {
                LogCommandFailed(_logger, "TogglePlayPause", sourceId, ex);
            }
        }
    }

    /// <inheritdoc/>
    public async Task NextAsync(string sourceId, CancellationToken ct)
    {
        var session = FindRawSession(sourceId);
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipNextAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or OperationCanceledException)
        {
            if (_logger is not null)
            {
                LogCommandFailed(_logger, "NextAsync", sourceId, ex);
            }
        }
    }

    /// <inheritdoc/>
    public async Task PreviousAsync(string sourceId, CancellationToken ct)
    {
        var session = FindRawSession(sourceId);
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipPreviousAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or OperationCanceledException)
        {
            if (_logger is not null)
            {
                LogCommandFailed(_logger, "PreviousAsync", sourceId, ex);
            }
        }
    }

    /// <inheritdoc/>
    public async Task SeekAsync(string sourceId, TimeSpan position, CancellationToken ct)
    {
        var session = FindRawSession(sourceId);
        if (session is null)
        {
            return;
        }

        try
        {
            var clampedTicks = Math.Max(0L, position.Ticks);
            await session.TryChangePlaybackPositionAsync(clampedTicks).AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or OperationCanceledException)
        {
            if (_logger is not null)
            {
                LogCommandFailed(_logger, "SeekAsync", sourceId, ex);
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCore();
        }
        finally
        {
            _lifecycleLock.Release();
        }

        _lifecycleLock.Dispose();
    }

    private void StopCore()
    {
        _lifetimeCts?.Cancel();
        _lifetimeCts?.Dispose();
        _lifetimeCts = null;

        if (_manager is not null)
        {
            _manager.SessionsChanged -= OnManagerSessionsChanged;
            _manager.CurrentSessionChanged -= OnManagerSessionsChanged;
            _manager = null;
        }

        lock (_sessionsLock)
        {
            foreach (var entry in _tracked.Values)
            {
                DetachSessionHandlers(entry.Session);
            }

            _tracked.Clear();
            _snapshot = [];
        }

        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private GlobalSystemMediaTransportControlsSession? FindRawSession(string sourceId)
    {
        lock (_sessionsLock)
        {
            return _tracked.TryGetValue(sourceId, out var tracked)
                ? tracked.Session
                : null;
        }
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        SyncSessionsLocked(sender);
        RunBackgroundRefresh(() => RefreshAllSessionsAsync(onlyMissingMetadata: true));
    }

    private void SyncSessionsLocked(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> rawSessions;
        try
        {
            rawSessions = manager.GetSessions();
        }
        catch (COMException)
        {
            return;
        }

        var currentIds = new HashSet<string>(StringComparer.Ordinal);
        lock (_sessionsLock)
        {
            foreach (var session in rawSessions)
            {
                var id = session.SourceAppUserModelId;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                currentIds.Add(id);
                if (!_tracked.ContainsKey(id))
                {
                    AttachSessionHandlers(session);
                    _tracked[id] = new TrackedSession(id, session);
                }
            }

            var removedIds = _tracked.Keys.Where(id => !currentIds.Contains(id)).ToList();
            foreach (var removedId in removedIds)
            {
                if (_tracked.Remove(removedId, out var removed))
                {
                    DetachSessionHandlers(removed.Session);
                }
            }

            RebuildSnapshotLocked();
        }
    }

    private void AttachSessionHandlers(GlobalSystemMediaTransportControlsSession session)
    {
        session.MediaPropertiesChanged += OnSessionPropertiesChanged;
        session.PlaybackInfoChanged += OnSessionStateChanged;
        session.TimelinePropertiesChanged += OnSessionStateChanged;
    }

    private void DetachSessionHandlers(GlobalSystemMediaTransportControlsSession session)
    {
        session.MediaPropertiesChanged -= OnSessionPropertiesChanged;
        session.PlaybackInfoChanged -= OnSessionStateChanged;
        session.TimelinePropertiesChanged -= OnSessionStateChanged;
    }

    private void OnSessionPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args)
    {
        RunBackgroundRefresh(() => RefreshSingleSessionAsync(sender, reloadProperties: true));
    }

    private void OnSessionStateChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        RunBackgroundRefresh(() => RefreshSingleSessionAsync(sender, reloadProperties: false));
    }

    private void RunBackgroundRefresh(Func<Task> work)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is COMException or IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                if (_logger is not null)
                {
                    LogRefreshFailed(_logger, "background", ex);
                }
            }
        });
    }

    private async Task RefreshAllSessionsAsync(bool onlyMissingMetadata)
    {
        List<GlobalSystemMediaTransportControlsSession> sessions;
        lock (_sessionsLock)
        {
            sessions = _tracked.Values.Select(v => v.Session).ToList();
        }

        foreach (var session in sessions)
        {
            await RefreshSingleSessionAsync(session, reloadProperties: !onlyMissingMetadata).ConfigureAwait(false);
        }

        if (sessions.Count == 0)
        {
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task RefreshSingleSessionAsync(
        GlobalSystemMediaTransportControlsSession session,
        bool reloadProperties)
    {
        var token = _lifetimeCts?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested)
        {
            return;
        }

        var sourceId = session.SourceAppUserModelId;
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return;
        }

        try
        {
            string title = string.Empty;
            string artist = string.Empty;
            string albumTitle = string.Empty;
            byte[]? thumbnailBytes = null;
            var haveMetadata = false;

            lock (_sessionsLock)
            {
                if (_tracked.TryGetValue(sourceId, out var existing) && existing.Track is not null)
                {
                    title = existing.Track.Title;
                    artist = existing.Track.Artist;
                    albumTitle = existing.Track.AlbumTitle;
                    thumbnailBytes = existing.Track.ThumbnailBytes;
                    haveMetadata = true;
                }
            }

            if (reloadProperties || !haveMetadata)
            {
                var props = await session.TryGetMediaPropertiesAsync().AsTask(token).ConfigureAwait(false);
                if (props is not null)
                {
                    var newTitle = props.Title ?? string.Empty;
                    var newArtist = props.Artist ?? string.Empty;
                    var newAlbum = props.AlbumTitle ?? string.Empty;
                    var metadataChanged = !haveMetadata ||
                        !string.Equals(newTitle, title, StringComparison.Ordinal) ||
                        !string.Equals(newArtist, artist, StringComparison.Ordinal) ||
                        !string.Equals(newAlbum, albumTitle, StringComparison.Ordinal);

                    title = newTitle;
                    artist = newArtist;
                    albumTitle = newAlbum;

                    if (metadataChanged || thumbnailBytes is null)
                    {
                        thumbnailBytes = await ReadThumbnailBytesAsync(props.Thumbnail, token).ConfigureAwait(false);
                    }
                }
            }

            var playbackInfo = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            var playbackState = MapPlaybackState(playbackInfo?.PlaybackStatus);
            var controls = playbackInfo?.Controls;
            var duration = timeline is not null && timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            var position = timeline is not null
                ? timeline.Position - timeline.StartTime
                : TimeSpan.Zero;
            if (position < TimeSpan.Zero)
            {
                position = TimeSpan.Zero;
            }

            var timestamp = timeline?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            var displayName = FormatSourceName(sourceId);

            var info = new MediaTrackInfo(
                SourceId: sourceId,
                SourceDisplayName: displayName,
                Title: title,
                Artist: artist,
                AlbumTitle: albumTitle,
                PlaybackState: playbackState,
                Position: position,
                Duration: duration,
                PositionTimestampUtc: timestamp,
                ThumbnailBytes: thumbnailBytes,
                CanPlay: controls?.IsPlayEnabled ?? false,
                CanPause: controls?.IsPauseEnabled ?? false,
                CanNext: controls?.IsNextEnabled ?? false,
                CanPrevious: controls?.IsPreviousEnabled ?? false,
                CanSeek: controls?.IsPlaybackPositionEnabled ?? false);

            lock (_sessionsLock)
            {
                if (!_tracked.TryGetValue(sourceId, out var tracked))
                {
                    return;
                }

                tracked.Track = info;
                RebuildSnapshotLocked();
            }

            SessionsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is COMException or IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            if (_logger is not null)
            {
                LogRefreshFailed(_logger, sourceId, ex);
            }
        }
    }

    private void RebuildSnapshotLocked()
    {
        string? currentId = null;
        try
        {
            currentId = _manager?.GetCurrentSession()?.SourceAppUserModelId;
        }
        catch (COMException)
        {
        }

        _snapshot = _tracked.Values
            .Where(t => t.Track is not null)
            .Select(t => t.Track!)
            .OrderByDescending(t => t.PlaybackState == MediaPlaybackState.Playing)
            .ThenByDescending(t => string.Equals(t.SourceId, currentId, StringComparison.Ordinal))
            .ThenBy(t => t.SourceDisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static MediaPlaybackState MapPlaybackState(GlobalSystemMediaTransportControlsSessionPlaybackStatus? status) =>
        status switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
            _ => MediaPlaybackState.Stopped
        };

    /// <summary>
    /// Formats a Windows AppUserModelId or executable name into a concise source display name.
    /// </summary>
    public static string FormatSourceName(string sourceAppUserModelId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppUserModelId))
        {
            return string.Empty;
        }

        var bangIndex = sourceAppUserModelId.LastIndexOf('!');
        var candidate = bangIndex >= 0 && bangIndex + 1 < sourceAppUserModelId.Length
            ? sourceAppUserModelId[(bangIndex + 1)..]
            : sourceAppUserModelId;

        if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.GetFileNameWithoutExtension(candidate);
        }

        if (candidate.Equals("msedge", StringComparison.OrdinalIgnoreCase))
        {
            return "Edge";
        }

        if (candidate.Equals("chrome", StringComparison.OrdinalIgnoreCase))
        {
            return "Chrome";
        }

        if (candidate.Equals("firefox", StringComparison.OrdinalIgnoreCase))
        {
            return "Firefox";
        }

        if (candidate.Contains('.', StringComparison.Ordinal))
        {
            var segments = candidate.Split('.', StringSplitOptions.RemoveEmptyEntries);
            candidate = segments.Length > 0 ? segments[^1] : candidate;
        }

        if (candidate.Length > 1 && char.IsLower(candidate[0]))
        {
            return string.Concat(char.ToUpperInvariant(candidate[0]).ToString(), candidate[1..]);
        }

        return candidate;
    }

    private static async Task<byte[]?> ReadThumbnailBytesAsync(
        IRandomAccessStreamReference? thumbnail,
        CancellationToken ct)
    {
        if (thumbnail is null)
        {
            return null;
        }

        try
        {
            using var ras = await thumbnail.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
            if (ras is null || ras.Size == 0 || ras.Size > _maxThumbnailBytes)
            {
                return null;
            }

            await using var stream = ras.AsStreamForRead();
            using var buffer = new MemoryStream((int)ras.Size);
            await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is COMException or IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to initialize Windows media session manager.")]
    private static partial void LogManagerInitFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "SMTC command {Command} failed for {SourceId}.")]
    private static partial void LogCommandFailed(ILogger logger, string command, string sourceId, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to refresh SMTC session {SourceId}.")]
    private static partial void LogRefreshFailed(ILogger logger, string sourceId, Exception ex);

    private sealed class TrackedSession(
        string sourceId,
        GlobalSystemMediaTransportControlsSession session)
    {
        public string SourceId { get; } = sourceId;
        public GlobalSystemMediaTransportControlsSession Session { get; } = session;
        public MediaTrackInfo? Track { get; set; }
    }
}
