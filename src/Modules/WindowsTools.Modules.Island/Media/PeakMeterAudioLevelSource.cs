using Microsoft.Extensions.Logging;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Reads output peak levels. Abstracts <see cref="AudioPeakMeter"/> so the bar logic can be tested without audio hardware.
/// </summary>
public interface IPeakLevelMeter
{
    /// <summary>
    /// Gets the peak sample value across all channels.
    /// </summary>
    /// <param name="peak">Peak in the range 0..1; 0 when unavailable.</param>
    /// <returns><c>true</c> if a level was read; <c>false</c> if there is no playback device.</returns>
    bool TryGetPeak(out float peak);

    /// <summary>
    /// Gets the peak sample value of each channel.
    /// </summary>
    /// <param name="peaks">Destination for per-channel peaks in the range 0..1.</param>
    /// <returns>Number of values written; 0 when unavailable.</returns>
    int GetChannelPeaks(Span<float> peaks);
}

/// <summary>
/// <see cref="IPeakLevelMeter"/> over the default playback device. Does not own the meter.
/// </summary>
/// <param name="meter">Meter shared by the module; the module disposes it.</param>
public sealed class AudioPeakMeterLevelMeter(AudioPeakMeter meter) : IPeakLevelMeter
{
    private readonly AudioPeakMeter _meter = meter ?? throw new ArgumentNullException(nameof(meter));

    /// <inheritdoc/>
    public bool TryGetPeak(out float peak) => _meter.TryGetPeak(out peak);

    /// <inheritdoc/>
    public int GetChannelPeaks(Span<float> peaks) => _meter.GetChannelPeaks(peaks);
}

/// <summary>
/// Turns raw peak readings into bar heights: maps amplitude to a loudness scale, spreads stereo channels across the
/// bars, adds slow decorrelated motion so bars do not move in lockstep, and smooths each bar with attack/release envelopes.
/// </summary>
/// <remarks>
/// Pure and deterministic for a given sequence of inputs, so it can be unit tested. Not thread-safe: call it from one
/// thread at a time.
/// </remarks>
public sealed class AudioLevelShaper
{
    /// <summary>
    /// Level in decibels (full scale) that maps to a flat bar. Quieter sound is treated as silence.
    /// </summary>
    public const float FloorDecibels = -42f;

    /// <summary>
    /// Default share of the loudness that the decorrelating motion may take away from a bar.
    /// </summary>
    public const float DefaultJitterDepth = 0.45f;

    /// <summary>
    /// Time constant used while a bar rises. Short, so beats show up at once.
    /// </summary>
    public static readonly TimeSpan AttackTime = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// Time constant used while a bar falls. Longer than <see cref="AttackTime"/>, so bars fall smoothly instead of flickering.
    /// </summary>
    public static readonly TimeSpan ReleaseTime = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan _nominalStep = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan _maxStep = TimeSpan.FromMilliseconds(500);

    private readonly float _jitterDepth;
    private float[] _envelope = [];
    private TimeSpan? _lastTime;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioLevelShaper"/> class.
    /// </summary>
    /// <param name="jitterDepth">Share (0..1) of the loudness the decorrelating motion may take away; 0 turns it off.</param>
    public AudioLevelShaper(float jitterDepth = DefaultJitterDepth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(jitterDepth, 0f);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(jitterDepth, 1f);
        _jitterDepth = jitterDepth;
    }

    /// <summary>
    /// Maps a linear peak (0..1) to loudness (0..1) on a decibel scale, so quiet passages still move the bars.
    /// </summary>
    /// <param name="peak">Linear peak amplitude.</param>
    public static float ToLoudness(float peak)
    {
        if (!(peak > 0f))
        {
            return 0f;
        }

        var decibels = 20f * MathF.Log10(Math.Min(peak, 1f));
        return Math.Clamp((decibels - FloorDecibels) / -FloorDecibels, 0f, 1f);
    }

    /// <summary>
    /// Forgets the envelope state, so the next call starts from flat bars.
    /// </summary>
    public void Reset()
    {
        Array.Clear(_envelope);
        _lastTime = null;
    }

    /// <summary>
    /// Advances the envelopes to <paramref name="time"/> and writes the bar levels (0..1).
    /// </summary>
    /// <param name="time">Time since the bars started moving. Going back in time resets the envelopes.</param>
    /// <param name="peak">Overall peak across channels (0..1).</param>
    /// <param name="channelPeaks">Per-channel peaks (0..1); empty or one item for mono.</param>
    /// <param name="levels">Destination, one item per bar.</param>
    public void Process(TimeSpan time, float peak, ReadOnlySpan<float> channelPeaks, Span<float> levels)
    {
        if (_envelope.Length != levels.Length)
        {
            _envelope = new float[levels.Length];
            _lastTime = null;
        }

        TimeSpan step;
        if (_lastTime is not { } last || time < last || time - last > _maxStep)
        {
            // First sample after start or a long stall: do not let a huge step snap bars straight to the target.
            Array.Clear(_envelope);
            step = _nominalStep;
        }
        else
        {
            step = time - last;
        }

        _lastTime = time;

        var overall = Math.Clamp(peak, 0f, 1f);
        float left;
        float right;
        if (channelPeaks.Length >= 2)
        {
            left = channelPeaks[0];
            right = channelPeaks[1];
        }
        else
        {
            left = right = channelPeaks.Length == 1 ? channelPeaks[0] : overall;
        }

        overall = Math.Max(overall, Math.Max(left, right));
        var attack = 1f - MathF.Exp((float)(-step.TotalMilliseconds / AttackTime.TotalMilliseconds));
        var release = 1f - MathF.Exp((float)(-step.TotalMilliseconds / ReleaseTime.TotalMilliseconds));
        var seconds = time.TotalSeconds;

        for (var bar = 0; bar < levels.Length; bar++)
        {
            // Bars spread left to right across the stereo image, mixed with the overall peak so a hard-panned
            // track still lights every bar a little.
            var position = levels.Length == 1 ? 0.5f : bar / (float)(levels.Length - 1);
            var channel = left + ((right - left) * position);
            var target = ToLoudness((0.6f * channel) + (0.4f * overall)) * Jitter(bar, seconds);

            var envelope = _envelope[bar];
            envelope += (target - envelope) * (target > envelope ? attack : release);
            _envelope[bar] = envelope;

            levels[bar] = Math.Clamp(
                MusicBarsMotion.RestLevel + ((1f - MusicBarsMotion.RestLevel) * envelope),
                MusicBarsMotion.RestLevel,
                1f);
        }
    }

    private float Jitter(int bar, double seconds)
    {
        if (_jitterDepth <= 0f)
        {
            return 1f;
        }

        // Two slow sines per bar with different, non-harmonic rates: equal input still gives bars different heights.
        var slot = bar % 4;
        var first = Math.Sin(2 * Math.PI * (((1.15 + (0.53 * slot)) * seconds) + (0.37 * bar)));
        var second = Math.Sin(2 * Math.PI * (((3.4 - (0.41 * slot)) * seconds) + (0.61 * bar)));
        var wave = 0.5 + (0.5 * ((0.6 * first) + (0.4 * second)));
        return 1f - (_jitterDepth * (float)wave);
    }
}

/// <summary>
/// Music bar levels that follow the sound of the default playback device. When there is no playback device,
/// it falls back to the decorative pattern of <see cref="SyntheticAudioLevelSource"/>.
/// </summary>
/// <remarks>
/// <para>
/// The meter measures everything the device plays, not only the app in the media session.
/// </para>
/// <para>
/// Threading: call <see cref="GetLevels"/> from one background (MTA) thread at a time, never from the UI thread.
/// </para>
/// </remarks>
public sealed partial class PeakMeterAudioLevelSource : IAudioLevelSource
{
    private const int _maxChannels = 8;

    private readonly IPeakLevelMeter _meter;
    private readonly IAudioLevelSource _fallback;
    private readonly AudioLevelShaper _shaper;
    private readonly ILogger? _logger;
    private volatile bool _isLive;
    private bool? _reportedLive;
    private TimeSpan? _lastTime;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeakMeterAudioLevelSource"/> class.
    /// </summary>
    /// <param name="meter">Peak meter; not owned.</param>
    /// <param name="logger">Optional logger; one line is written each time the bars switch between live and decorative levels.</param>
    /// <param name="fallback">Levels to use when the meter has no device; defaults to <see cref="SyntheticAudioLevelSource"/>.</param>
    /// <param name="shaper">Peak-to-bar shaping; defaults to a new <see cref="AudioLevelShaper"/>.</param>
    public PeakMeterAudioLevelSource(
        IPeakLevelMeter meter,
        ILogger? logger = null,
        IAudioLevelSource? fallback = null,
        AudioLevelShaper? shaper = null)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _meter = meter;
        _logger = logger;
        _fallback = fallback ?? new SyntheticAudioLevelSource();
        _shaper = shaper ?? new AudioLevelShaper();
    }

    /// <summary>
    /// Gets a value indicating whether the last read came from the playback device (<c>false</c> while the fallback is used).
    /// </summary>
    public bool IsLive => _isLive;

    /// <inheritdoc/>
    public void GetLevels(TimeSpan time, Span<float> levels)
    {
        if (_lastTime is { } last && time < last)
        {
            // The bars started moving again: report the live/decorative mode once more for this run.
            _shaper.Reset();
            _reportedLive = null;
        }

        _lastTime = time;

        Span<float> channels = stackalloc float[_maxChannels];
        var live = _meter.TryGetPeak(out var peak);
        var channelCount = live ? _meter.GetChannelPeaks(channels) : 0;
        _isLive = live;
        Report(live);

        if (!live)
        {
            _shaper.Reset();
            _fallback.GetLevels(time, levels);
            return;
        }

        _shaper.Process(time, peak, channels[..channelCount], levels);
    }

    private void Report(bool live)
    {
        if (_reportedLive == live)
        {
            return;
        }

        _reportedLive = live;
        if (_logger is null)
        {
            return;
        }

        if (live)
        {
            LogLive(_logger);
        }
        else
        {
            LogFallback(_logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Music bars follow live levels of the default playback device.")]
    private static partial void LogLive(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "No playback device to meter; music bars use the decorative pattern.")]
    private static partial void LogFallback(ILogger logger);
}
