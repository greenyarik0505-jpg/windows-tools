using WindowsTools.Core.Settings;
using WindowsTools.Modules.Island.Media;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Unit tests for the Island music bars rules, the synthetic level pattern and the stored on/off switch.
/// </summary>
public sealed class IslandMusicBarsTests
{
    /// <summary>
    /// Verifies that the pill bars move only for featured, collapsed, visible, playing media with animations on.
    /// </summary>
    [Theory]
    [InlineData(true, false, false, MediaPlaybackState.Playing, true, true, MusicBarsState.Animating)]
    [InlineData(true, false, false, MediaPlaybackState.Paused, true, true, MusicBarsState.Resting)]
    [InlineData(true, false, false, MediaPlaybackState.Playing, true, false, MusicBarsState.Resting)]
    [InlineData(true, false, false, MediaPlaybackState.Playing, false, true, MusicBarsState.Hidden)]
    [InlineData(true, true, false, MediaPlaybackState.Playing, true, true, MusicBarsState.Hidden)]
    [InlineData(true, false, true, MediaPlaybackState.Playing, true, true, MusicBarsState.Hidden)]
    [InlineData(false, false, false, MediaPlaybackState.Playing, true, true, MusicBarsState.Hidden)]
    public void ResolvePillFollowsIslandAndPlayback(
        bool isMediaFeatured,
        bool isExpanded,
        bool isHiddenForFullscreen,
        MediaPlaybackState playbackState,
        bool isEnabled,
        bool animationsEnabled,
        MusicBarsState expected)
    {
        var state = MusicBarsMotion.ResolvePill(
            isMediaFeatured,
            isExpanded,
            isHiddenForFullscreen,
            playbackState,
            isEnabled,
            animationsEnabled);

        Assert.Equal(expected, state);
    }

    /// <summary>
    /// Verifies that the pill hides the bars when there is no track.
    /// </summary>
    [Fact]
    public void ResolvePillHidesWithoutTrack()
    {
        Assert.Equal(
            MusicBarsState.Hidden,
            MusicBarsMotion.ResolvePill(true, false, false, null, true, true));
    }

    /// <summary>
    /// Verifies that the card keeps the bars visible (they are the switch) but flat unless playing and enabled.
    /// </summary>
    [Fact]
    public void ResolveCardKeepsSwitchVisible()
    {
        Assert.Equal(MusicBarsState.Animating, MusicBarsMotion.ResolveCard(MediaPlaybackState.Playing, true, true));
        Assert.Equal(MusicBarsState.Resting, MusicBarsMotion.ResolveCard(MediaPlaybackState.Playing, false, true));
        Assert.Equal(MusicBarsState.Resting, MusicBarsMotion.ResolveCard(MediaPlaybackState.Paused, true, true));
        Assert.Equal(MusicBarsState.Resting, MusicBarsMotion.ResolveCard(MediaPlaybackState.Playing, true, false));
        Assert.Equal(MusicBarsState.Hidden, MusicBarsMotion.ResolveCard(null, true, true));
    }

    /// <summary>
    /// Verifies that baked keyframes stay in range, close the loop and differ between bars.
    /// </summary>
    [Fact]
    public void LoopKeyFramesAreSeamlessAndVaried()
    {
        var frames = MusicBarsMotion.BuildLoopKeyFrames(
            new SyntheticAudioLevelSource(),
            barCount: 4,
            SyntheticAudioLevelSource.LoopDuration,
            frameCount: 24);

        Assert.Equal(4, frames.Length);
        foreach (var bar in frames)
        {
            Assert.Equal(25, bar.Length);
            Assert.Equal(bar[0], bar[^1]);
            Assert.All(bar, level => Assert.InRange(level, MusicBarsMotion.RestLevel, 1f));
            Assert.True(bar.Max() - bar.Min() > 0.2f, "Each bar should visibly move.");
        }

        Assert.NotEqual(frames[0], frames[1]);
    }

    /// <summary>
    /// Verifies that the synthetic pattern repeats exactly after one loop, so the compositor loop has no jump.
    /// </summary>
    [Fact]
    public void SyntheticPatternIsPeriodic()
    {
        var source = new SyntheticAudioLevelSource();
        Span<float> start = stackalloc float[4];
        Span<float> nextLoop = stackalloc float[4];

        source.GetLevels(TimeSpan.FromMilliseconds(300), start);
        source.GetLevels(TimeSpan.FromMilliseconds(300) + SyntheticAudioLevelSource.LoopDuration, nextLoop);

        Assert.False(source.IsLive);
        for (var i = 0; i < start.Length; i++)
        {
            Assert.Equal(start[i], nextLoop[i], 0.0001f);
        }
    }

    /// <summary>
    /// Verifies that the switch is on by default, persists when turned off and reloads.
    /// </summary>
    [Fact]
    public async Task PreferencesPersistSwitch()
    {
        var store = new InMemorySettingsStore();
        var preferences = new MusicBarsPreferences(store);
        var changes = 0;
        preferences.Changed += (_, _) => changes++;

        await preferences.LoadAsync(CancellationToken.None);
        Assert.True(preferences.IsEnabled);
        Assert.Equal(0, changes);

        await preferences.SetEnabledAsync(false);
        await preferences.SetEnabledAsync(false);
        Assert.False(preferences.IsEnabled);
        Assert.Equal(1, changes);

        var reloaded = new MusicBarsPreferences(store);
        await reloaded.LoadAsync(CancellationToken.None);
        Assert.False(reloaded.IsEnabled);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
            where T : class =>
            Task.FromResult(_sections.TryGetValue(sectionId, out var value) && value is T typed ? typed : defaultValue);

        public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
            where T : class
        {
            _sections[sectionId] = value;
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
            return Task.CompletedTask;
        }
    }
}
