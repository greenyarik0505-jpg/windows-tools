using WindowsTools.Modules.Island.Media;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests Up next queue visibility rules for supported vs SMTC-only media players.</summary>
public sealed class IslandUpNextTests
{
    /// <summary>Verifies Up next stays hidden for standard SMTC tracks without a queue and shows when queued tracks exist.</summary>
    [Fact]
    public void HidesUpNextForSmtcOnlyPlayersAndShowsWhenQueueProvided()
    {
        var smtcTrack = new MediaTrackInfo(
            "chrome.exe",
            "Chrome",
            "Current Song",
            "Artist",
            string.Empty,
            MediaPlaybackState.Playing,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(3),
            DateTimeOffset.UtcNow);

        Assert.False(MediaTrackInfo.ShouldShowUpNext(null));
        Assert.False(MediaTrackInfo.ShouldShowUpNext(smtcTrack));

        var withQueue = smtcTrack with { UpNextTracks = ["Next Track 1", "Next Track 2"] };
        Assert.True(MediaTrackInfo.ShouldShowUpNext(withQueue));
    }
}
