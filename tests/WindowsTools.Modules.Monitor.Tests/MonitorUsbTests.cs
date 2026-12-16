using WindowsTools.Core.Activities;
using WindowsTools.Modules.Monitor.Usb;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Unit tests for external USB device filtering, connect/disconnect alerts, and clean stop.</summary>
public sealed class MonitorUsbTests
{
    /// <summary>Verifies internal root hubs, composite children, and controllers are excluded while real devices stay.</summary>
    [Theory]
    [InlineData(@"USB\ROOT_HUB30\5&5559F&0&0", "USB Root Hub (USB 3.0)", false)]
    [InlineData(@"USB\VID_09DA&PID_31E0&MI_00\7&1EAB", "USB Input Device", false)]
    [InlineData(@"USB\VID_046D&PID_C336&LAMPARRAY\7&93", "G213", false)]
    [InlineData(@"USB\VID_1234&PID_5678\123", "Generic USB Hub", false)]
    [InlineData(@"PCI\VEN_8086&DEV_A12F\3", "USB xHCI Host Controller", false)]
    [InlineData(@"USB\VID_046D&PID_C336\1771354E3431", "G213", true)]
    [InlineData(@"\\?\USB#VID_046D&PID_C336#1771354E3431#{a5dcbf10-6530-11d2-901f-00c04fb951ed}", "G213", true)]
    [InlineData(@"USB\VID_0781&PID_5583\4C530001", "SanDisk Ultra", true)]
    public void FiltersInternalHubsAndSystemDevices(string instanceId, string name, bool expectedTracked) =>
        Assert.Equal(expectedTracked, UsbDeviceClassifier.ShouldTrackDevice(instanceId, name));

    /// <summary>Verifies startup enumeration stays silent while later attach/detach notify briefly and clean up.</summary>
    [Fact]
    public async Task TracksExternalUsbDevicesAndPublishesTransientAttachDetachAsync()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var source = new FakeUsbSource();
        await using var service = new UsbMonitorService(source, hub, timeProvider: clock);
        await service.StartAsync();

        var existing = new UsbDeviceEntry("id-1", @"USB\VID_046D&PID_C336\1", "G213");
        source.EmitConnected(existing);
        source.CompleteEnumeration();
        Assert.Single(service.GetDevices());
        Assert.Null(service.LastNotice);
        Assert.Null(hub.PrimaryActivity);

        var flash = new UsbDeviceEntry("id-2", @"USB\VID_0781&PID_5583\2", "SanDisk Ultra");
        source.EmitConnected(flash);
        Assert.Equal(2, service.GetDevices().Count);
        Assert.True(service.LastNotice?.IsConnected);
        Assert.Equal("SanDisk Ultra", hub.PrimaryActivity?.Title);

        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Null(service.LastNotice);
        Assert.Null(hub.PrimaryActivity);

        source.EmitDisconnected("id-2");
        Assert.Single(service.GetDevices());
        Assert.False(service.LastNotice?.IsConnected);
        Assert.NotNull(hub.PrimaryActivity);

        await service.StopAsync();
        Assert.Empty(service.GetDevices());
        Assert.Null(hub.PrimaryActivity);
        Assert.False(source.IsStarted);
    }

    private sealed class FakeUsbSource : IUsbDeviceSource
    {
        public event EventHandler<UsbDeviceEntry>? DeviceConnected;
        public event EventHandler<string>? DeviceDisconnected;
        public event EventHandler? InitialEnumerationCompleted;
        public bool IsStarted { get; private set; }
        public Task StartAsync(CancellationToken ct) { IsStarted = true; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken ct) { IsStarted = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { IsStarted = false; return ValueTask.CompletedTask; }
        public void EmitConnected(UsbDeviceEntry entry) => DeviceConnected?.Invoke(this, entry);
        public void EmitDisconnected(string id) => DeviceDisconnected?.Invoke(this, id);
        public void CompleteEnumeration() => InitialEnumerationCompleted?.Invoke(this, EventArgs.Empty);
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
