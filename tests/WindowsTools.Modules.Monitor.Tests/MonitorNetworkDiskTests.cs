using WindowsTools.Modules.Monitor.NetworkDisk;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Unit tests for network adapter filtering, removable drive updates, and demand-driven polling.</summary>
public sealed class MonitorNetworkDiskTests
{
    /// <summary>Verifies adapter selection computes either summed rates or single-adapter rates cleanly.</summary>
    [Fact]
    public void ComputesAllVsSpecificAdapterThroughputWithoutDisconnectionSpikes()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddSeconds(2);

        var r0 = new RawNetworkDiskSample(
            t0,
            [
                new NetworkAdapterSample("eth", "Ethernet", 1_000_000, 500_000),
                new NetworkAdapterSample("wifi", "Wi-Fi", 2_000_000, 100_000)
            ],
            [new DiskVolumeSample(@"C:\", "System", DriveType.Fixed, 100L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024)]);

        var r1 = new RawNetworkDiskSample(
            t1,
            [
                new NetworkAdapterSample("eth", "Ethernet", 1_400_000, 700_000),  // +200 KB/s down, +100 KB/s up
                new NetworkAdapterSample("wifi", "Wi-Fi", 2_100_000, 140_000),   // +50 KB/s down, +20 KB/s up
                new NetworkAdapterSample("usb", "USB Tether", 9_999_999, 999_999) // new adapter should not spike!
            ],
            [
                new DiskVolumeSample(@"C:\", "System", DriveType.Fixed, 100L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024),
                new DiskVolumeSample(@"E:\", "USB Drive", DriveType.Removable, 16L * 1024 * 1024 * 1024, 32L * 1024 * 1024 * 1024)
            ]);

        var allSnap = NetworkDiskCalculator.ComputeSnapshot(r0, r1, selectedAdapterId: null);
        Assert.Equal(250_000, allSnap.DownloadBytesPerSec, precision: 2);
        Assert.Equal(120_000, allSnap.UploadBytesPerSec, precision: 2);
        Assert.Equal(2, allSnap.Drives.Count);
        Assert.Equal(50.0, allSnap.Drives[1].UsedPercent, precision: 2);

        var wifiSnap = NetworkDiskCalculator.ComputeSnapshot(r0, r1, selectedAdapterId: "wifi");
        Assert.Equal(50_000, wifiSnap.DownloadBytesPerSec, precision: 2);
        Assert.Equal(20_000, wifiSnap.UploadBytesPerSec, precision: 2);
        Assert.Equal("wifi", wifiSnap.SelectedAdapterId);
    }

    /// <summary>Verifies removable drives appear/disappear dynamically and polling stops completely when hidden.</summary>
    [Fact]
    public void TracksRemovableDrivesDynamicallyAndPollsOnlyWhenVisible()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var tick = 0;
        var source = new StubSource(() =>
        {
            tick++;
            var drives = tick == 2
                ? (DiskVolumeSample[])[new(@"C:\", "OS", DriveType.Fixed, 50, 100), new(@"F:\", "Flash", DriveType.Removable, 20, 40)]
                : [new(@"C:\", "OS", DriveType.Fixed, 50, 100)];
            return new RawNetworkDiskSample(
                clock.GetUtcNow(),
                [new NetworkAdapterSample("eth", "Ethernet", tick * 1024L, tick * 512L)],
                drives);
        });

        using var service = new NetworkDiskService(source, clock);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0, tick);

        service.SetViewerActive(true);
        Assert.True(service.IsPolling);
        Assert.Single(service.LatestSnapshot.Drives);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, service.LatestSnapshot.Drives.Count);
        Assert.Equal(1024, service.LatestSnapshot.DownloadBytesPerSec, precision: 2);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Single(service.LatestSnapshot.Drives);

        service.SetViewerActive(false);
        Assert.False(service.IsPolling);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(3, tick);

        service.SetViewerActive(true);
        service.Stop();
        Assert.False(service.IsPolling);
    }

    private sealed class StubSource(Func<RawNetworkDiskSample?> probe) : INetworkDiskSource
    {
        public RawNetworkDiskSample? CaptureSample() => probe();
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
