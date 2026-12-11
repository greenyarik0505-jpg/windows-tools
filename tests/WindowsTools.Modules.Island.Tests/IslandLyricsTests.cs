using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Media;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests LRC timestamp parsing, disabled-by-default opt-in, local disk cache, and stop cleanup.</summary>
public sealed class IslandLyricsTests
{
    /// <summary>Verifies LRC timestamp parsing selects the active lyric line for a given playback offset.</summary>
    [Fact]
    public void ParsesLrcTimestampsAndFindsActiveLine()
    {
        var lines = LrcParser.Parse("[00:05.50]First line\n[00:12.250]Second line");
        Assert.Equal(2, lines.Count);

        var lyrics = new TrackLyrics("k", lines, null);
        Assert.Equal(string.Empty, lyrics.GetActiveLine(TimeSpan.FromSeconds(2)));
        Assert.Equal("First line", lyrics.GetActiveLine(TimeSpan.FromSeconds(8)));
        Assert.Equal("Second line", lyrics.GetActiveLine(TimeSpan.FromSeconds(15)));
    }

    /// <summary>Verifies lyrics are disabled by default, cached locally on fetch, and stopped cleanly.</summary>
    [Fact]
    public async Task DisabledByDefaultCachesLocallyWhenEnabledAndStopsCleanly()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"wt-lyrics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDir);

        var hub = new ActivityHub();
        var mediaSource = new FakeMediaSource();
        var publisher = new MediaActivityPublisher(hub, mediaSource);
        var provider = new FakeLyricsProvider();

        await using var service = new MediaLyricsService(provider, cacheDirectory: cacheDir);
        await service.StartAsync(publisher, CancellationToken.None);

        Assert.False(service.IsEnabled);
        Assert.Equal(0, provider.CallCount);
        Assert.Null(service.CurrentLyrics);

        await service.SetEnabledAsync(true);
        Assert.Equal(1, provider.CallCount);
        Assert.NotNull(service.CurrentLyrics);

        // Reload fresh service with same local cache directory; remote provider must NOT be called again.
        await using var second = new MediaLyricsService(provider, cacheDirectory: cacheDir);
        await second.StartAsync(publisher, CancellationToken.None);
        await second.SetEnabledAsync(true);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal("Chorus", second.CurrentLyrics?.GetActiveLine(TimeSpan.FromSeconds(10)));

        await second.StopAsync();
        await service.StopAsync();
        publisher.Dispose();
    }

    private sealed class FakeLyricsProvider : ILyricsProvider
    {
        public int CallCount { get; private set; }

        public Task<TrackLyrics?> FetchAsync(string artist, string title, TimeSpan duration, CancellationToken ct)
        {
            CallCount++;
            var key = LrcParser.BuildCacheKey(artist, title);
            return Task.FromResult<TrackLyrics?>(new TrackLyrics(key, [new LyricLine(TimeSpan.FromSeconds(5), "Chorus")], null));
        }
    }

    private sealed class FakeMediaSource : IMediaSessionSource
    {
        private readonly MediaTrackInfo _track = new(
            "spotify.exe",
            "Spotify",
            "Song",
            "Artist",
            string.Empty,
            MediaPlaybackState.Playing,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(3),
            DateTimeOffset.UtcNow);

        public event EventHandler? SessionsChanged { add { } remove { } }
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public IReadOnlyList<MediaTrackInfo> GetSessions() => [_track];
        public Task TogglePlayPauseAsync(string sourceId, CancellationToken ct) => Task.CompletedTask;
        public Task NextAsync(string sourceId, CancellationToken ct) => Task.CompletedTask;
        public Task PreviousAsync(string sourceId, CancellationToken ct) => Task.CompletedTask;
        public Task SeekAsync(string sourceId, TimeSpan position, CancellationToken ct) => Task.CompletedTask;
    }
}
