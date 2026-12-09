using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Media;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Unit tests for Island media session publishing, source switching, transport commands, and lifecycle cleanup.
/// </summary>
public sealed class IslandMediaTests
{
    /// <summary>
    /// Verifies that an active playing session is published to <see cref="IActivityHub"/> with track and artist info.
    /// </summary>
    [Fact]
    public void PublishesActiveTrackAndDisappearsWhenNothingPlays()
    {
        var hub = new ActivityHub();
        var source = new FakeMediaSessionSource();
        using var publisher = new MediaActivityPublisher(hub, source);

        Assert.Null(hub.PrimaryActivity);

        source.SetSessions(CreateTrack("spotify", "Spotify", "Midnight City", "M83", MediaPlaybackState.Playing));

        Assert.NotNull(hub.PrimaryActivity);
        Assert.Equal("media", hub.PrimaryActivity.Id);
        Assert.Equal("island", hub.PrimaryActivity.ModuleId);
        Assert.Equal("Midnight City", hub.PrimaryActivity.Title);
        Assert.Equal("M83 · Spotify", hub.PrimaryActivity.Subtitle);

        source.SetSessions(CreateTrack("spotify", "Spotify", "Midnight City", "M83", MediaPlaybackState.Stopped));

        Assert.Null(hub.PrimaryActivity);
        Assert.Null(publisher.CurrentTrack);
        Assert.Empty(publisher.AvailableSessions);
    }

    /// <summary>
    /// Verifies that paused sessions are not shown when no session is actively playing.
    /// </summary>
    [Fact]
    public void KeepsPausedSessionVisibleDuringGracePeriodAndHidesWhenStoppedOrExpired()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var source = new FakeMediaSessionSource();
        using var publisher = new MediaActivityPublisher(
            hub,
            source,
            timeProvider: clock,
            pauseGracePeriod: TimeSpan.FromMinutes(2));

        // Paused session on initial launch stays hidden.
        source.SetSessions(CreateTrack("spotify", "Spotify", "Track A", "Artist A", MediaPlaybackState.Paused));
        Assert.Null(hub.PrimaryActivity);

        // Once playing, pausing keeps the card visible so the user can hit Play again.
        source.SetSessions(CreateTrack("spotify", "Spotify", "Track A", "Artist A", MediaPlaybackState.Playing));
        Assert.NotNull(hub.PrimaryActivity);

        source.SetSessions(CreateTrack("spotify", "Spotify", "Track A", "Artist A", MediaPlaybackState.Paused));
        Assert.NotNull(hub.PrimaryActivity);

        clock.Advance(TimeSpan.FromMinutes(1));
        publisher.Refresh();
        Assert.NotNull(hub.PrimaryActivity);

        clock.Advance(TimeSpan.FromMinutes(2));
        publisher.Refresh();
        Assert.Null(hub.PrimaryActivity);
        Assert.Empty(hub.Activities);
    }

    private sealed class TestTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    /// <summary>
    /// Verifies multi-source switching between simultaneous media sessions.
    /// </summary>
    [Fact]
    public void SupportsSwitchingBetweenMultipleMediaSources()
    {
        var hub = new ActivityHub();
        var source = new FakeMediaSessionSource();
        using var publisher = new MediaActivityPublisher(hub, source);

        source.SetSessions(
            CreateTrack("spotify", "Spotify", "Track One", "Artist One", MediaPlaybackState.Playing),
            CreateTrack("edge", "Edge", "Video Two", "Channel Two", MediaPlaybackState.Playing));

        Assert.Equal(2, publisher.AvailableSessions.Count);
        Assert.Equal("spotify", publisher.CurrentTrack?.SourceId);
        Assert.Equal("Track One", hub.PrimaryActivity?.Title);

        publisher.SelectNextSource();

        Assert.Equal("edge", publisher.CurrentTrack?.SourceId);
        Assert.Equal("Video Two", hub.PrimaryActivity?.Title);
        Assert.Equal("Channel Two · Edge", hub.PrimaryActivity?.Subtitle);

        publisher.SelectNextSource();

        Assert.Equal("spotify", publisher.CurrentTrack?.SourceId);
    }

    /// <summary>
    /// Verifies that playback control commands target the currently selected session.
    /// </summary>
    [Fact]
    public async Task DispatchesTransportCommandsToSelectedSourceAsync()
    {
        var hub = new ActivityHub();
        var source = new FakeMediaSessionSource();
        using var publisher = new MediaActivityPublisher(hub, source);

        source.SetSessions(
            CreateTrack("spotify", "Spotify", "Song 1", "Artist 1", MediaPlaybackState.Playing),
            CreateTrack("chrome", "Chrome", "Podcast 2", "Host 2", MediaPlaybackState.Playing));

        publisher.SelectSource("chrome");

        await publisher.TogglePlayPauseAsync();
        await publisher.NextAsync();
        await publisher.PreviousAsync();
        await publisher.SeekAsync(TimeSpan.FromSeconds(42));

        Assert.Equal(
            [
                "toggle:chrome",
                "next:chrome",
                "prev:chrome",
                "seek:chrome:42"
            ],
            source.Commands);
    }

    /// <summary>
    /// Verifies that elapsed playback estimation advances while playing and clamps to track duration.
    /// </summary>
    [Fact]
    public void CalculatesEffectivePlaybackPositionSafely()
    {
        var sampledAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var track = new MediaTrackInfo(
            SourceId: "spotify",
            SourceDisplayName: "Spotify",
            Title: "Track",
            Artist: "Artist",
            AlbumTitle: "Album",
            PlaybackState: MediaPlaybackState.Playing,
            Position: TimeSpan.FromSeconds(30),
            Duration: TimeSpan.FromSeconds(60),
            PositionTimestampUtc: sampledAt);

        Assert.Equal(TimeSpan.FromSeconds(45), track.GetEffectivePosition(sampledAt.AddSeconds(15)));
        Assert.Equal(TimeSpan.FromSeconds(60), track.GetEffectivePosition(sampledAt.AddSeconds(90)));

        var paused = track with { PlaybackState = MediaPlaybackState.Paused };
        Assert.Equal(TimeSpan.FromSeconds(30), paused.GetEffectivePosition(sampledAt.AddSeconds(15)));
    }

    /// <summary>
    /// Verifies source app identifier formatting into concise user-friendly labels.
    /// </summary>
    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("msedge.exe", "Edge")]
    [InlineData("chrome.exe", "Chrome")]
    [InlineData("Mozilla.Firefox_n80bbvh6b1yt2!App", "App")]
    [InlineData("vlc.exe", "Vlc")]
    public void FormatsSourceDisplayName(string appId, string expected)
    {
        Assert.Equal(expected, WindowsMediaSessionSource.FormatSourceName(appId));
    }

    /// <summary>
    /// Verifies that <see cref="IslandModule"/> starts and stops media monitoring cleanly across disable/enable cycles.
    /// </summary>
    [Fact]
    public async Task IslandModuleStartsAndStopsMediaMonitoringCleanlyAsync()
    {
        var hub = new ActivityHub();
        await using var source = new FakeMediaSessionSource();
        source.SetSessions(CreateTrack("spotify", "Spotify", "Song", "Artist", MediaPlaybackState.Playing));

        var module = new IslandModule(hub, source);

        await module.StartAsync(CancellationToken.None);
        Assert.True(source.IsStarted);
        Assert.NotNull(hub.PrimaryActivity);

        await module.StopAsync(CancellationToken.None);
        Assert.False(source.IsStarted);
        Assert.Null(hub.PrimaryActivity);
    }

    private static MediaTrackInfo CreateTrack(
        string sourceId,
        string sourceName,
        string title,
        string artist,
        MediaPlaybackState state) =>
        new(
            SourceId: sourceId,
            SourceDisplayName: sourceName,
            Title: title,
            Artist: artist,
            AlbumTitle: "Album",
            PlaybackState: state,
            Position: TimeSpan.FromSeconds(10),
            Duration: TimeSpan.FromMinutes(3),
            PositionTimestampUtc: DateTimeOffset.UtcNow,
            ThumbnailBytes: [1, 2, 3, 4]);

    private sealed class FakeMediaSessionSource : IMediaSessionSource
    {
        private IReadOnlyList<MediaTrackInfo> _sessions = [];

        public event EventHandler? SessionsChanged;

        public bool IsStarted { get; private set; }

        public List<string> Commands { get; } = [];

        public void SetSessions(params MediaTrackInfo[] sessions)
        {
            _sessions = sessions;
            SessionsChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task StartAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            IsStarted = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            IsStarted = false;
            return Task.CompletedTask;
        }

        public IReadOnlyList<MediaTrackInfo> GetSessions() => _sessions;

        public Task TogglePlayPauseAsync(string sourceId, CancellationToken ct)
        {
            Commands.Add($"toggle:{sourceId}");
            return Task.CompletedTask;
        }

        public Task NextAsync(string sourceId, CancellationToken ct)
        {
            Commands.Add($"next:{sourceId}");
            return Task.CompletedTask;
        }

        public Task PreviousAsync(string sourceId, CancellationToken ct)
        {
            Commands.Add($"prev:{sourceId}");
            return Task.CompletedTask;
        }

        public Task SeekAsync(string sourceId, TimeSpan position, CancellationToken ct)
        {
            Commands.Add($"seek:{sourceId}:{(int)position.TotalSeconds}");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsStarted = false;
            return ValueTask.CompletedTask;
        }
    }
}
