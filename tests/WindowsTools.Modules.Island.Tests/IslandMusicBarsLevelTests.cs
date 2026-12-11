using WindowsTools.Modules.Island.Media;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Unit tests for live music bar levels: peak shaping, the meter-backed source and the UI hand-off pump.
/// </summary>
public sealed class IslandMusicBarsLevelTests
{
    private const int _barCount = 4;
    private static readonly TimeSpan _step = TimeSpan.FromMilliseconds(33);

    /// <summary>
    /// Verifies that silence keeps every bar at the rest height.
    /// </summary>
    [Fact]
    public void ShaperKeepsBarsAtRestInSilence()
    {
        var shaper = new AudioLevelShaper();
        var levels = new float[_barCount];

        for (var i = 0; i < 30; i++)
        {
            shaper.Process(_step * i, 0f, [0f, 0f], levels);
        }

        Assert.All(levels, level => Assert.Equal(MusicBarsMotion.RestLevel, level, 3));
    }

    /// <summary>
    /// Verifies the decibel mapping: full scale is the top, the floor and below are silence, and it grows with the peak.
    /// </summary>
    [Fact]
    public void LoudnessFollowsDecibelScale()
    {
        Assert.Equal(1f, AudioLevelShaper.ToLoudness(1f), 3);
        Assert.Equal(0f, AudioLevelShaper.ToLoudness(0f));
        Assert.Equal(0f, AudioLevelShaper.ToLoudness(float.NaN));
        Assert.Equal(0f, AudioLevelShaper.ToLoudness(0.001f));
        Assert.True(AudioLevelShaper.ToLoudness(0.1f) > 0.4f);
        Assert.True(AudioLevelShaper.ToLoudness(0.5f) > AudioLevelShaper.ToLoudness(0.1f));
    }

    /// <summary>
    /// Verifies that bars rise fast (attack) and fall slowly (release).
    /// </summary>
    [Fact]
    public void ShaperRisesFastAndFallsSlowly()
    {
        var shaper = new AudioLevelShaper(jitterDepth: 0f);
        var levels = new float[_barCount];
        var time = TimeSpan.Zero;

        shaper.Process(time, 0f, [0f, 0f], levels);
        for (var i = 0; i < 2; i++)
        {
            time += _step;
            shaper.Process(time, 1f, [1f, 1f], levels);
        }

        // About 66 ms of loud sound puts the bars close to the top.
        Assert.All(levels, level => Assert.True(level > 0.9f, $"Attack too slow: {level}"));

        for (var i = 0; i < 3; i++)
        {
            time += _step;
            shaper.Process(time, 0f, [0f, 0f], levels);
        }

        // About 100 ms of silence later the bars are still clearly up, then they settle at rest.
        Assert.All(levels, level => Assert.True(level > 0.6f, $"Release too fast: {level}"));

        for (var i = 0; i < 60; i++)
        {
            time += _step;
            shaper.Process(time, 0f, [0f, 0f], levels);
        }

        Assert.All(levels, level => Assert.Equal(MusicBarsMotion.RestLevel, level, 2));
    }

    /// <summary>
    /// Verifies that a loud left channel lifts the left bars more than the right ones.
    /// </summary>
    [Fact]
    public void ShaperSpreadsChannelsAcrossBars()
    {
        var shaper = new AudioLevelShaper(jitterDepth: 0f);
        var levels = new float[_barCount];

        for (var i = 0; i < 20; i++)
        {
            shaper.Process(_step * i, 0.8f, [0.8f, 0.01f], levels);
        }

        Assert.True(levels[0] > levels[1]);
        Assert.True(levels[1] > levels[2]);
        Assert.True(levels[2] > levels[3]);
        Assert.True(levels[3] > MusicBarsMotion.RestLevel, "The overall peak should lift the quiet side a little.");
    }

    /// <summary>
    /// Verifies that mono input (one channel or none) moves every bar.
    /// </summary>
    [Fact]
    public void ShaperHandlesMono()
    {
        var shaper = new AudioLevelShaper(jitterDepth: 0f);
        var oneChannel = new float[_barCount];
        var noChannels = new float[_barCount];

        for (var i = 0; i < 10; i++)
        {
            shaper.Process(_step * i, 0.5f, [0.5f], oneChannel);
        }

        shaper.Reset();
        for (var i = 0; i < 10; i++)
        {
            shaper.Process(_step * i, 0.5f, [], noChannels);
        }

        Assert.All(oneChannel, level => Assert.True(level > 0.8f));
        Assert.Equal(oneChannel, noChannels);
    }

    /// <summary>
    /// Verifies that with the same input on every bar the bars still differ over time instead of moving in lockstep.
    /// </summary>
    [Fact]
    public void ShaperDecorrelatesBars()
    {
        var shaper = new AudioLevelShaper();
        var levels = new float[_barCount];
        var history = new float[_barCount][];
        const int frames = 90;
        for (var bar = 0; bar < _barCount; bar++)
        {
            history[bar] = new float[frames];
        }

        for (var frame = 0; frame < frames; frame++)
        {
            shaper.Process(_step * frame, 0.6f, [0.6f, 0.6f], levels);
            for (var bar = 0; bar < _barCount; bar++)
            {
                history[bar][frame] = levels[bar];
            }
        }

        for (var a = 0; a < _barCount; a++)
        {
            Assert.True(history[a].Max() - history[a].Min() > 0.05f, $"Bar {a} does not move.");
            for (var b = a + 1; b < _barCount; b++)
            {
                Assert.True(Correlation(history[a], history[b]) < 0.9, $"Bars {a} and {b} move in lockstep.");
            }
        }
    }

    /// <summary>
    /// Verifies that the source follows the meter and reports itself as live.
    /// </summary>
    [Fact]
    public void SourceUsesMeterWhenDeviceIsPresent()
    {
        var meter = new FakePeakMeter { HasDevice = true, Peak = 0.7f, Channels = [0.7f, 0.7f] };
        var source = new PeakMeterAudioLevelSource(meter, shaper: new AudioLevelShaper(jitterDepth: 0f));
        var levels = new float[_barCount];

        for (var i = 0; i < 10; i++)
        {
            source.GetLevels(_step * i, levels);
        }

        Assert.True(source.IsLive);
        Assert.All(levels, level => Assert.True(level > 0.8f));
        Assert.Equal(10, meter.PeakReads);
    }

    /// <summary>
    /// Verifies that without a playback device the source plays the synthetic pattern, and goes live once a device appears.
    /// </summary>
    [Fact]
    public void SourceFallsBackToSyntheticWithoutDevice()
    {
        var meter = new FakePeakMeter { HasDevice = false };
        var source = new PeakMeterAudioLevelSource(meter);
        var synthetic = new SyntheticAudioLevelSource();
        var levels = new float[_barCount];
        var expected = new float[_barCount];

        var time = TimeSpan.FromMilliseconds(500);
        source.GetLevels(time, levels);
        synthetic.GetLevels(time, expected);

        Assert.False(source.IsLive);
        Assert.Equal(expected, levels);

        meter.HasDevice = true;
        meter.Peak = 0f;
        meter.Channels = [0f, 0f];
        source.GetLevels(time + _step, levels);

        Assert.True(source.IsLive);
        Assert.All(levels, level => Assert.Equal(MusicBarsMotion.RestLevel, level, 3));
    }

    /// <summary>
    /// Verifies that the pump does nothing until started and nothing after it stops.
    /// </summary>
    [Fact]
    public void PumpPollsOnlyWhileRunning()
    {
        var source = new CountingSource();
        var queue = new Queue<Action>();
        var applied = 0;
        using var pump = new MusicBarsLevelPump(source, _barCount, Enqueue(queue), _ => applied++, new ManualTimeProvider());

        pump.Poll();
        Assert.Equal(0, source.Calls);

        pump.Start();
        pump.Poll();
        RunAll(queue);
        Assert.Equal(1, source.Calls);
        Assert.Equal(1, applied);

        pump.Stop();
        pump.Poll();
        RunAll(queue);
        Assert.Equal(1, source.Calls);
        Assert.Equal(1, applied);
        Assert.False(pump.IsRunning);
    }

    /// <summary>
    /// Verifies that polls made while the UI thread is busy are coalesced into one apply with the newest levels.
    /// </summary>
    [Fact]
    public void PumpCoalescesUiUpdates()
    {
        var source = new CountingSource();
        var queue = new Queue<Action>();
        var appliedValues = new List<float>();
        using var pump = new MusicBarsLevelPump(
            source,
            _barCount,
            Enqueue(queue),
            levels => appliedValues.Add(levels[0]),
            new ManualTimeProvider());

        pump.Start();
        pump.Poll();
        pump.Poll();
        pump.Poll();

        Assert.Single(queue);
        RunAll(queue);
        Assert.Equal(3f, Assert.Single(appliedValues));

        pump.Poll();
        RunAll(queue);
        Assert.Equal(2, appliedValues.Count);
        Assert.Equal(4f, appliedValues[1]);
    }

    /// <summary>
    /// Verifies that levels queued before a stop are dropped instead of being applied later.
    /// </summary>
    [Fact]
    public void PumpDropsLevelsQueuedBeforeStop()
    {
        var source = new CountingSource();
        var queue = new Queue<Action>();
        var applied = 0;
        using var pump = new MusicBarsLevelPump(source, _barCount, Enqueue(queue), _ => applied++, new ManualTimeProvider());

        pump.Start();
        pump.Poll();
        pump.Stop();
        RunAll(queue);

        Assert.Equal(0, applied);
    }

    /// <summary>
    /// Verifies that the pump starts a timer at the poll interval and disposes it on stop.
    /// </summary>
    [Fact]
    public void PumpOwnsItsTimer()
    {
        var time = new ManualTimeProvider();
        using var pump = new MusicBarsLevelPump(new CountingSource(), _barCount, _ => true, _ => { }, time);

        pump.Start();
        Assert.NotNull(time.LastTimer);
        Assert.Equal(MusicBarsLevelPump.PollInterval, time.LastTimer!.Period);
        Assert.False(time.LastTimer.IsDisposed);

        pump.Stop();
        Assert.True(time.LastTimer.IsDisposed);
    }

    private static Func<Action, bool> Enqueue(Queue<Action> queue) => action =>
    {
        queue.Enqueue(action);
        return true;
    };

    private static void RunAll(Queue<Action> queue)
    {
        while (queue.TryDequeue(out var action))
        {
            action();
        }
    }

    private static double Correlation(float[] x, float[] y)
    {
        var meanX = x.Average();
        var meanY = y.Average();
        double covariance = 0;
        double varianceX = 0;
        double varianceY = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var dx = x[i] - meanX;
            var dy = y[i] - meanY;
            covariance += dx * dy;
            varianceX += dx * dx;
            varianceY += dy * dy;
        }

        return covariance / Math.Sqrt(varianceX * varianceY);
    }

    private sealed class FakePeakMeter : IPeakLevelMeter
    {
        public bool HasDevice { get; set; }

        public float Peak { get; set; }

        public float[] Channels { get; set; } = [];

        public int PeakReads { get; private set; }

        public bool TryGetPeak(out float peak)
        {
            PeakReads++;
            peak = HasDevice ? Peak : 0f;
            return HasDevice;
        }

        public int GetChannelPeaks(Span<float> peaks)
        {
            if (!HasDevice)
            {
                return 0;
            }

            var count = Math.Min(Channels.Length, peaks.Length);
            Channels.AsSpan(0, count).CopyTo(peaks);
            return count;
        }
    }

    private sealed class CountingSource : IAudioLevelSource
    {
        public int Calls { get; private set; }

        public bool IsLive => true;

        public void GetLevels(TimeSpan time, Span<float> levels)
        {
            Calls++;
            levels.Fill(Calls);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public ManualTimer? LastTimer { get; private set; }

        public override long GetTimestamp() => 0;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            LastTimer = new ManualTimer(period);
            return LastTimer;
        }
    }

    private sealed class ManualTimer(TimeSpan period) : ITimer
    {
        public TimeSpan Period { get; } = period;

        public bool IsDisposed { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period) => !IsDisposed;

        public void Dispose() => IsDisposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
