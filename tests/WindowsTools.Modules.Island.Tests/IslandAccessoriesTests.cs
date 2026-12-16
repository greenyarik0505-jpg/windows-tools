using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Accessories;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Unit tests for wireless accessory battery parsing, low-battery discharge alerts, and clean teardown.</summary>
public sealed class IslandAccessoriesTests
{
    /// <summary>Verifies battery values outside 0..100 or non-numeric never fabricate percentages.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData(-1, null)]
    [InlineData(101, null)]
    [InlineData("80%", null)]
    [InlineData(0, 0)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    public void ParsesBatteryOnlyWhenValid(object? raw, int? expected) =>
        Assert.Equal(expected, AccessoryClassifier.ParseBatteryPercent(raw));

    /// <summary>Verifies devices without battery report no fake percentage and alerts fire once per discharge cycle.</summary>
    [Fact]
    public async Task WarnsOncePerDischargeCycleAndNeverInventsBatteryPercentAsync()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var source = new FakeAccessorySource();
        await using var service = new AccessoryMonitorService(hub, source, timeProvider: clock, connectBannerDuration: TimeSpan.FromSeconds(5));
        await service.StartAsync();

        var mouse = new AccessoryDeviceInfo("mouse-1", "MX Master", IsConnected: true, BatteryPercent: null, AccessoryKind.Mouse);
        source.CompleteInitialEnumeration();
        source.EmitUpdated(mouse);

        Assert.NotNull(service.ActiveBanner);
        Assert.Equal(AccessoryAlertKind.Connected, service.ActiveBanner.AlertKind);
        Assert.Null(hub.PrimaryActivity?.Progress);
        Assert.Equal("Connected", hub.PrimaryActivity?.Subtitle);

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Null(service.ActiveBanner);
        Assert.Null(hub.PrimaryActivity);

        // Drop to 20% -> triggers 1 High-priority warning.
        source.EmitUpdated(mouse with { BatteryPercent = 20 });
        Assert.Equal(AccessoryAlertKind.LowBattery, service.ActiveBanner?.AlertKind);
        Assert.Equal(ActivityPriority.High, hub.PrimaryActivity?.Priority);
        service.DismissBanner();
        Assert.Null(service.ActiveBanner);

        // Fluctuating within 19..24% (same discharge cycle) must NOT warn again.
        source.EmitUpdated(mouse with { BatteryPercent = 21 });
        source.EmitUpdated(mouse with { BatteryPercent = 18 });
        Assert.Null(service.ActiveBanner);

        // Recharge >= 25% resets discharge cycle, so dropping back to <= 20% warns once again.
        source.EmitUpdated(mouse with { BatteryPercent = 80 });
        source.EmitUpdated(mouse with { BatteryPercent = 15 });
        Assert.Equal(AccessoryAlertKind.LowBattery, service.ActiveBanner?.AlertKind);

        await service.StopAsync();
        Assert.Empty(service.GetConnectedDevices());
        Assert.Null(hub.PrimaryActivity);
        Assert.False(source.IsStarted);
    }

    private sealed class FakeAccessorySource : IAccessorySource
    {
        public event EventHandler<AccessoryDeviceInfo>? AccessoryUpdated;
        public event EventHandler<string>? AccessoryRemoved;
        public event EventHandler? InitialEnumerationCompleted;
        public bool IsStarted { get; private set; }
        public Task StartAsync(CancellationToken ct) { IsStarted = true; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken ct) { IsStarted = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { IsStarted = false; return ValueTask.CompletedTask; }
        public void EmitUpdated(AccessoryDeviceInfo info) => AccessoryUpdated?.Invoke(this, info);
        public void EmitRemoved(string id) => AccessoryRemoved?.Invoke(this, id);
        public void CompleteInitialEnumeration() => InitialEnumerationCompleted?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _utcNow; } }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer(this, callback, state);
            lock (_sync) { _timers.Add(t); }
            return t;
        }
        public void Advance(TimeSpan delta)
        {
            FakeTimer[] copy;
            lock (_sync) { _utcNow += delta; copy = [.. _timers]; }
            foreach (var t in copy) { t.Fire(); }
        }
        private sealed class FakeTimer(FakeClock owner, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed) { callback(state); } }
            public bool Change(TimeSpan d, TimeSpan p) => !_disposed;
            public void Dispose() { _disposed = true; lock (owner._sync) { owner._timers.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
