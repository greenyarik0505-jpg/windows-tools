using WindowsTools.Modules.Monitor.SystemMetrics;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Unit tests for CPU utilization math, memory usage, top processes, and zero-idle polling.</summary>
public sealed class MonitorSystemMetricsTests
{
    /// <summary>Verifies Task-Manager CPU percentage subtracts idle from kernel time accurately.</summary>
    [Fact]
    public void ComputesCpuMemoryAndTopProcessesFromConsecutiveSamples()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddSeconds(2);

        // 4 logical cores * 2s = 8s total CPU time across system.
        // KernelDelta=6s (includes Idle=4s -> active kernel=2s), UserDelta=2s => 4s active / 8s total = 50% CPU.
        var s0 = new RawSystemMetricsSample(
            t0,
            new CpuTimesSample(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8)),
            TotalPhysicalBytes: 16L * 1024 * 1024 * 1024,
            AvailablePhysicalBytes: 6L * 1024 * 1024 * 1024,
            [
                new ProcessMetricsSample(101, "chrome", TimeSpan.FromSeconds(2), 600L * 1024 * 1024),
                new ProcessMetricsSample(202, "code", TimeSpan.FromSeconds(1), 400L * 1024 * 1024)
            ]);

        var s1 = new RawSystemMetricsSample(
            t1,
            new CpuTimesSample(TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(12)),
            TotalPhysicalBytes: 16L * 1024 * 1024 * 1024,
            AvailablePhysicalBytes: 6L * 1024 * 1024 * 1024,
            [
                new ProcessMetricsSample(101, "chrome", TimeSpan.FromSeconds(4.4), 650L * 1024 * 1024), // +2.4s / 8s = 30%
                new ProcessMetricsSample(202, "code", TimeSpan.FromSeconds(1.8), 900L * 1024 * 1024)    // +0.8s / 8s = 10%
            ]);

        var snap = SystemMetricsCalculator.ComputeSnapshot(s0, s1, logicalProcessors: 4);

        Assert.Equal(50.0, snap.CpuUsagePercent, precision: 2);
        Assert.Equal(4, snap.LogicalProcessors);
        Assert.Equal(10L * 1024 * 1024 * 1024, snap.UsedMemoryBytes);
        Assert.Equal(62.5, snap.MemoryUsagePercent, precision: 2);
        Assert.Equal(2, snap.TopProcesses.Count);
        Assert.Equal("chrome", snap.TopProcesses[0].Name);
        Assert.Equal(30.0, snap.TopProcesses[0].CpuPercent, precision: 2);
        Assert.Equal("code", snap.TopProcesses[1].Name);
        Assert.Equal(10.0, snap.TopProcesses[1].CpuPercent, precision: 2);
    }

    /// <summary>Verifies polling stays off when hidden and tears down timers immediately on hide or Stop.</summary>
    [Fact]
    public void PollsOnlyWhileViewerIsActiveAndStopsCleanly()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var captures = 0;
        var source = new StubMetricsSource(() =>
        {
            captures++;
            return new RawSystemMetricsSample(
                clock.GetUtcNow(),
                new CpuTimesSample(TimeSpan.FromSeconds(captures * 2), TimeSpan.FromSeconds(captures), TimeSpan.FromSeconds(captures)),
                8L * 1024 * 1024 * 1024,
                4L * 1024 * 1024 * 1024,
                []);
        });

        using var service = new SystemMetricsService(source, clock, logicalProcessors: 4);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, captures);

        service.SetViewerActive(true);
        Assert.True(service.IsPolling);
        Assert.Equal(1, captures);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, captures);
        Assert.Equal(50.0, service.LatestSnapshot.MemoryUsagePercent, precision: 2);

        service.SetViewerActive(false);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(2, captures);

        service.SetViewerActive(true);
        service.Stop();
        Assert.False(service.IsPolling);
    }

    [Fact]
    public void FailingTimerSampleDoesNotCrashAndPollingRecovers()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var captures = 0;
        var source = new StubMetricsSource(() =>
        {
            captures++;
            if (captures == 2)
            {
                throw new InvalidOperationException("simulated per-process report failure");
            }

            return new RawSystemMetricsSample(
                clock.GetUtcNow(),
                new CpuTimesSample(TimeSpan.FromSeconds(captures * 2), TimeSpan.FromSeconds(captures), TimeSpan.FromSeconds(captures)),
                8L * 1024 * 1024 * 1024,
                2L * 1024 * 1024 * 1024,
                []);
        });

        using var service = new SystemMetricsService(source, clock, logicalProcessors: 4);
        service.SetViewerActive(true);

        var tick = Record.Exception(() => clock.Advance(TimeSpan.FromSeconds(1)));
        Assert.Null(tick);
        Assert.True(service.IsPolling);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3, captures);
        Assert.Equal(75.0, service.LatestSnapshot.MemoryUsagePercent, precision: 2);
    }

    [Fact]
    public void DeferredViewerActivationSkipsSynchronousUiThreadCapture()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var captures = 0;
        var source = new StubMetricsSource(() =>
        {
            captures++;
            return new RawSystemMetricsSample(
                clock.GetUtcNow(),
                new CpuTimesSample(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
                8L * 1024 * 1024 * 1024,
                4L * 1024 * 1024 * 1024,
                []);
        });

        using var service = new SystemMetricsService(source, clock, logicalProcessors: 4);
        service.SetViewerActive(true, sampleSynchronously: false);

        Assert.Equal(0, captures);
        Assert.True(service.IsPolling);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, captures);
    }

    private sealed class StubMetricsSource(Func<RawSystemMetricsSample?> probe) : ISystemMetricsSource
    {
        public RawSystemMetricsSample? CaptureSample() => probe();
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _utcNow; } }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer(this, callback, state, period);
            lock (_sync) { _timers.Add(t); }
            return t;
        }

        public void Advance(TimeSpan delta)
        {
            FakeTimer[] copy;
            lock (_sync) { _utcNow += delta; copy = [.. _timers]; }
            foreach (var t in copy) { t.Fire(); }
        }

        private sealed class FakeTimer(FakeClock owner, TimerCallback callback, object? state, TimeSpan period) : ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed && period != Timeout.InfiniteTimeSpan) { callback(state); } }
            public bool Change(TimeSpan d, TimeSpan p) => !_disposed;
            public void Dispose() { _disposed = true; lock (owner._sync) { owner._timers.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
