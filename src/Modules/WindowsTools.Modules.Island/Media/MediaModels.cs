namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Playback state for a media session displayed in Island.
/// </summary>
public enum MediaPlaybackState
{
    /// <inheritdoc/>
    Stopped = 0,
    /// <inheritdoc/>
    Playing = 1,
    /// <inheritdoc/>
    Paused = 2
}

/// <summary>
/// Snapshot of a system media transport session.
/// </summary>
/// <param name="SourceId">Unique session identifier (app user model id).</param>
/// <param name="SourceDisplayName">Friendly source app name.</param>
/// <param name="Title">Track title.</param>
/// <param name="Artist">Artist or channel name.</param>
/// <param name="AlbumTitle">Optional album title.</param>
/// <param name="PlaybackState">Current playback status.</param>
/// <param name="Position">Last reported playback position.</param>
/// <param name="Duration">Total track duration.</param>
/// <param name="PositionTimestampUtc">UTC timestamp when <paramref name="Position"/> was sampled.</param>
/// <param name="ThumbnailBytes">Optional encoded album art image bytes.</param>
/// <param name="CanPlay">Whether Play command is currently enabled.</param>
/// <param name="CanPause">Whether Pause command is currently enabled.</param>
/// <param name="CanNext">Whether Next track command is currently enabled.</param>
/// <param name="CanPrevious">Whether Previous track command is currently enabled.</param>
/// <param name="CanSeek">Whether timeline seeking is supported.</param>
/// <param name="UpNextTracks">Optional upcoming track titles reported by player adapters that expose playback queues.</param>
public sealed record MediaTrackInfo(
    string SourceId,
    string SourceDisplayName,
    string Title,
    string Artist,
    string AlbumTitle,
    MediaPlaybackState PlaybackState,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionTimestampUtc,
    byte[]? ThumbnailBytes = null,
    bool CanPlay = true,
    bool CanPause = true,
    bool CanNext = true,
    bool CanPrevious = true,
    bool CanSeek = true,
    IReadOnlyList<string>? UpNextTracks = null)
{
    /// <summary>
    /// Returns whether the expanded Island view should display the "Up next" queue block for <paramref name="track"/>.
    /// </summary>
    public static bool ShouldShowUpNext(MediaTrackInfo? track) =>
        track?.UpNextTracks is { Count: > 0 };
    /// <summary>
    /// Computes the estimated playback position at <paramref name="utcNow"/>.
    /// </summary>
    public TimeSpan GetEffectivePosition(DateTimeOffset utcNow)
    {
        if (Duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (PlaybackState != MediaPlaybackState.Playing)
        {
            return ClampPosition(Position, Duration);
        }

        var elapsed = utcNow - PositionTimestampUtc;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return ClampPosition(Position + elapsed, Duration);
    }

    private static TimeSpan ClampPosition(TimeSpan value, TimeSpan duration)
    {
        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return value > duration ? duration : value;
    }
}

/// <summary>
/// Abstraction over system media transport sessions for testability.
/// </summary>
public interface IMediaSessionSource : IAsyncDisposable
{
    /// <summary>
    /// Raised when available sessions or their metadata/playback/timeline change.
    /// </summary>
    event EventHandler? SessionsChanged;

    /// <summary>
    /// Starts observing system media sessions.
    /// </summary>
    Task StartAsync(CancellationToken ct);

    /// <summary>
    /// Stops observing system media sessions and releases all event subscriptions.
    /// </summary>
    Task StopAsync(CancellationToken ct);

    /// <summary>
    /// Returns the latest snapshot of active sessions.
    /// </summary>
    IReadOnlyList<MediaTrackInfo> GetSessions();

    /// <summary>
    /// Toggles play/pause on the specified session.
    /// </summary>
    Task TogglePlayPauseAsync(string sourceId, CancellationToken ct);

    /// <summary>
    /// Skips to the next track on the specified session.
    /// </summary>
    Task NextAsync(string sourceId, CancellationToken ct);

    /// <summary>
    /// Skips to the previous track on the specified session.
    /// </summary>
    Task PreviousAsync(string sourceId, CancellationToken ct);

    /// <summary>
    /// Seeks to <paramref name="position"/> on the specified session.
    /// </summary>
    Task SeekAsync(string sourceId, TimeSpan position, CancellationToken ct);
}
