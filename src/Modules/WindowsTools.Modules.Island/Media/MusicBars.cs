using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Supplies per-bar levels for the Island music bars.
/// </summary>
public interface IAudioLevelSource
{
    /// <summary>
    /// Gets a value indicating whether levels come from the real audio output (<c>true</c>)
    /// or from a decorative pattern that only follows the playback state (<c>false</c>).
    /// </summary>
    bool IsLive { get; }

    /// <summary>
    /// Writes the level of each bar (0..1) at <paramref name="time"/> into <paramref name="levels"/>.
    /// </summary>
    /// <param name="time">Time offset since the bars started moving.</param>
    /// <param name="levels">Destination, one item per bar.</param>
    void GetLevels(TimeSpan time, Span<float> levels);
}

/// <summary>
/// Decorative levels made of a few sine waves per bar. The pattern repeats exactly every
/// <see cref="LoopDuration"/>, so it can be baked into a looping compositor animation and costs no CPU per frame.
/// </summary>
/// <remarks>
/// It does not react to the actual sound. <see cref="PeakMeterAudioLevelSource"/> uses it when there is no playback
/// device to meter, and <see cref="MusicBarsView"/> plays it when it has no live source.
/// </remarks>
public sealed class SyntheticAudioLevelSource : IAudioLevelSource
{
    /// <summary>
    /// Length of one full loop of the pattern.
    /// </summary>
    public static readonly TimeSpan LoopDuration = TimeSpan.FromMilliseconds(2400);

    /// <inheritdoc/>
    public bool IsLive => false;

    /// <inheritdoc/>
    public void GetLevels(TimeSpan time, Span<float> levels)
    {
        var phase = time.TotalMilliseconds / LoopDuration.TotalMilliseconds;
        for (var bar = 0; bar < levels.Length; bar++)
        {
            // Whole numbers of cycles per loop keep the pattern seamless; different counts per bar keep bars out of step.
            var slow = Math.Sin(2 * Math.PI * (((bar % 3) + 2) * phase + (bar * 0.37)));
            var fast = Math.Sin(2 * Math.PI * ((((bar * 2) % 5) + 4) * phase + (bar * 0.61)));
            var mixed = 0.5 + (0.5 * ((0.65 * slow) + (0.35 * fast)));
            levels[bar] = (float)Math.Clamp(MusicBarsMotion.RestLevel + ((1 - MusicBarsMotion.RestLevel) * mixed), 0, 1);
        }
    }
}

/// <summary>
/// How the music bars should look right now.
/// </summary>
public enum MusicBarsState
{
    /// <summary>Bars are not shown.</summary>
    Hidden = 0,

    /// <summary>Bars are shown flat (paused, turned off, or animations disabled).</summary>
    Resting = 1,

    /// <summary>Bars move.</summary>
    Animating = 2,
}

/// <summary>
/// Pure rules and keyframe math for the Island music bars.
/// </summary>
public static class MusicBarsMotion
{
    /// <summary>
    /// Height of a resting bar, as a share of the full height.
    /// </summary>
    public const float RestLevel = 0.25f;

    /// <summary>
    /// Resolves the bars state for the collapsed pill.
    /// </summary>
    /// <param name="isMediaFeatured">Whether the media activity is the one the pill shows.</param>
    /// <param name="isExpanded">Whether the Island is expanded (the pill is not on screen then).</param>
    /// <param name="isHiddenForFullscreen">Whether the Island is hidden because a fullscreen app is active.</param>
    /// <param name="playbackState">Playback state of the current track, or <c>null</c> when there is none.</param>
    /// <param name="isEnabled">Whether the user keeps the bars turned on.</param>
    /// <param name="animationsEnabled">Whether Windows animation effects are on.</param>
    public static MusicBarsState ResolvePill(
        bool isMediaFeatured,
        bool isExpanded,
        bool isHiddenForFullscreen,
        MediaPlaybackState? playbackState,
        bool isEnabled,
        bool animationsEnabled)
    {
        if (!isMediaFeatured || isExpanded || isHiddenForFullscreen || playbackState is null || !isEnabled)
        {
            return MusicBarsState.Hidden;
        }

        return playbackState == MediaPlaybackState.Playing && animationsEnabled
            ? MusicBarsState.Animating
            : MusicBarsState.Resting;
    }

    /// <summary>
    /// Resolves the bars state for the expanded media card, where the bars also act as the on/off switch.
    /// </summary>
    /// <param name="playbackState">Playback state of the current track, or <c>null</c> when there is none.</param>
    /// <param name="isEnabled">Whether the user keeps the bars turned on.</param>
    /// <param name="animationsEnabled">Whether Windows animation effects are on.</param>
    public static MusicBarsState ResolveCard(MediaPlaybackState? playbackState, bool isEnabled, bool animationsEnabled)
    {
        if (playbackState is null)
        {
            return MusicBarsState.Hidden;
        }

        return isEnabled && animationsEnabled && playbackState == MediaPlaybackState.Playing
            ? MusicBarsState.Animating
            : MusicBarsState.Resting;
    }

    /// <summary>
    /// Samples <paramref name="source"/> over one loop and returns keyframes per bar: <c>result[bar][frame]</c>.
    /// The last frame repeats the first one so the loop has no visible jump.
    /// </summary>
    /// <param name="source">Level source.</param>
    /// <param name="barCount">Number of bars.</param>
    /// <param name="loopDuration">Loop length.</param>
    /// <param name="frameCount">Number of distinct keyframes per loop (the closing frame is added on top).</param>
    public static float[][] BuildLoopKeyFrames(IAudioLevelSource source, int barCount, TimeSpan loopDuration, int frameCount)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(barCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(frameCount, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(loopDuration, TimeSpan.Zero);

        var result = new float[barCount][];
        for (var bar = 0; bar < barCount; bar++)
        {
            result[bar] = new float[frameCount + 1];
        }

        Span<float> levels = stackalloc float[barCount];
        for (var frame = 0; frame < frameCount; frame++)
        {
            source.GetLevels(loopDuration * frame / frameCount, levels);
            for (var bar = 0; bar < barCount; bar++)
            {
                result[bar][frame] = Math.Clamp(levels[bar], 0f, 1f);
            }
        }

        for (var bar = 0; bar < barCount; bar++)
        {
            result[bar][frameCount] = result[bar][0];
        }

        return result;
    }
}

/// <summary>
/// Persisted on/off switch for the music bars.
/// </summary>
public sealed class MusicBarsPreferences
{
    /// <summary>
    /// Settings section the switch is stored in.
    /// </summary>
    public const string SectionId = "island_music_bars";

    private readonly ISettingsStore? _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicBarsPreferences"/> class.
    /// </summary>
    /// <param name="store">Settings store; when <c>null</c> the switch lives only in memory.</param>
    public MusicBarsPreferences(ISettingsStore? store)
    {
        _store = store;
    }

    /// <summary>
    /// Raised after <see cref="IsEnabled"/> changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets a value indicating whether the bars are turned on. On by default.
    /// </summary>
    public bool IsEnabled { get; private set; } = true;

    /// <summary>
    /// Loads the stored switch.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (_store is null)
        {
            return;
        }

        var document = await _store.LoadAsync(SectionId, new MusicBarsSettingsDocument(), ct).ConfigureAwait(false);
        SetEnabledCore(document.Enabled);
    }

    /// <summary>
    /// Turns the bars on or off and stores the choice.
    /// </summary>
    /// <param name="enabled">New value.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        if (!SetEnabledCore(enabled) || _store is null)
        {
            return;
        }

        await _store.SaveAsync(SectionId, new MusicBarsSettingsDocument { Enabled = enabled }, ct).ConfigureAwait(false);
    }

    private bool SetEnabledCore(bool enabled)
    {
        if (IsEnabled == enabled)
        {
            return false;
        }

        IsEnabled = enabled;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}

/// <summary>
/// Stored form of <see cref="MusicBarsPreferences"/>.
/// </summary>
public sealed class MusicBarsSettingsDocument : IVersionedSettings
{
    /// <inheritdoc/>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets a value indicating whether the music bars are on.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
