using WindowsTools.Modules.Monitor.Gpu;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Unit tests for multi-adapter GPU utilization, VRAM math, Perflib guard handling, and zero-idle polling.</summary>
public sealed class MonitorGpuTests
{
    /// <summary>Verifies integrated and discrete GPUs compute independent utilization and VRAM values.</summary>
    [Fact]
    public void ComputesSeparateMetricsForIntegratedAndDiscreteAdapters()
    {
        var igpu = new GpuAdapterInfo("luid_0x00000000_0x00001000", "Intel Iris Xe", IsIntegrated: true, TotalDedicatedBytes: 128L * 1024 * 1024);
        var dgpu = new GpuAdapterInfo("luid_0x00000000_0x00002000", "NVIDIA GeForce RTX 5050", IsIntegrated: false, TotalDedicatedBytes: 8L * 1024 * 1024 * 1024);

        var t0 = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var s0 = new RawGpuSample(
            t0,
            PerfTime100Ns: 10_000_000L,
            new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.OrdinalIgnoreCase)
            {
                [igpu.LuidKey] = new Dictionary<string, long> { ["eng_0_engtype_3D"] = 1_000_000L },
                [dgpu.LuidKey] = new Dictionary<string, long> { ["eng_0_engtype_3D"] = 2_000_000L, ["eng_1_engtype_VideoDecode"] = 500_000L }
            },
            new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase)
            {
                [igpu.LuidKey] = (64L * 1024 * 1024, 512L * 1024 * 1024),
                [dgpu.LuidKey] = (2L * 1024 * 1024 * 1024, 128L * 1024 * 1024)
            });

        // 1 second elapsed (10_000_000 100ns ticks): iGPU +15% on 3D; dGPU +60% on 3D and +20% on VideoDecode => max 60%.
        var s1 = new RawGpuSample(
            t0.AddSeconds(1),
            PerfTime100Ns: 20_000_000L,
            new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.OrdinalIgnoreCase)
            {
                [igpu.LuidKey] = new Dictionary<string, long> { ["eng_0_engtype_3D"] = 2_500_000L },
                [dgpu.LuidKey] = new Dictionary<string, long> { ["eng_0_engtype_3D"] = 8_000_000L, ["eng_1_engtype_VideoDecode"] = 2_500_000L }
            },
            s0.MemoryByLuid);

        var snap = GpuMetricsCalculator.ComputeSnapshot([igpu, dgpu], s0, s1);

        Assert.Equal(2, snap.Adapters.Count);
        Assert.True(snap.Adapters[0].IsIntegrated);
        Assert.Equal(15.0, snap.Adapters[0].UtilizationPercent, precision: 2);
        Assert.False(snap.Adapters[1].IsIntegrated);
        Assert.Equal(60.0, snap.Adapters[1].UtilizationPercent, precision: 2);
        Assert.Equal(2L * 1024 * 1024 * 1024, snap.Adapters[1].DedicatedUsedBytes);
        Assert.Equal(128L * 1024 * 1024, snap.Adapters[1].SharedUsedBytes);
    }

    /// <summary>Verifies invalid Perflib blobs degrade safely and polling runs only while viewer is visible.</summary>
    [Fact]
    public void HandlesInvalidPerflibAndPollsOnlyWhenVisible()
    {
        var ids = new GpuPerfCounterIds(1, 2, new HashSet<int> { 3 }, new HashSet<int> { 4 }, new HashSet<int> { 5 });
        Assert.Null(GpuMetricsCalculator.ParsePerflibBlob(null, ids, DateTimeOffset.UtcNow));
        Assert.Null(GpuMetricsCalculator.ParsePerflibBlob(new byte[100], ids, DateTimeOffset.UtcNow));

        var clock = new FakeClock(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var captures = 0;
        var source = new StubGpuSource(() =>
        {
            captures++;
            return new RawGpuSample(clock.GetUtcNow(), captures * 10_000_000L, new Dictionary<string, IReadOnlyDictionary<string, long>>(), new Dictionary<string, (long, long)>());
        });

        using var service = new GpuMonitorService(source, clock);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0, captures);

        service.SetViewerActive(true);
        Assert.True(service.IsPolling);
        Assert.Equal(1, captures);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, captures);

        service.SetViewerActive(false);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(2, captures);
    }

    private sealed class StubGpuSource(Func<RawGpuSample?> probe) : IGpuMetricsSource
    {
        public IReadOnlyList<GpuAdapterInfo> DiscoverAdapters() =>
            [new GpuAdapterInfo("luid_0x00000000_0x00001000", "Mock GPU", false, 4L * 1024 * 1024 * 1024)];
        public RawGpuSample? CaptureSample() => probe();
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
