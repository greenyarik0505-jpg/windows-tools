using System.Globalization;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Modules.Monitor.Power;
using WindowsTools.Modules.Monitor.Widgets;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Tests pinned widget persistence, shared sparkline coordinates, Island activity, and stop cleanup.</summary>
public sealed class MonitorWidgetsTests
{
    /// <summary>Verifies ring-buffer capping and pixel coordinate normalization.</summary>
    [Fact]
    public void ComputesNormalizedSparklineCoordinatesWithinBounds()
    {
        var series = new MetricHistorySeries(capacity: 3);
        series.Record(10);
        series.Record(50);
        series.Record(90);
        series.Record(100);

        Assert.Equal([50, 90, 100], series.Values);

        var coords = MetricHistorySeries.ComputeCoordinates(series.Values, 100, 40, 0, 100);
        Assert.Equal(3, coords.Count);
        Assert.Equal(0, coords[0].X);
        Assert.Equal(100, coords[2].X);
        Assert.True(coords[2].Y < coords[0].Y);
    }

    /// <summary>Verifies pinned widget persistence, Island activity updates, and clean timer stop.</summary>
    [Fact]
    public async Task PinsMetricsPublishesIslandActivityAndStopsCleanly()
    {
        var hub = new ActivityHub();
        var settingsStore = new FakeSettingsStore();
        var localization = new LocalizationService(settingsStore, () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        localization.RegisterProvider(
            new ReswStringResourceProvider(MonitorModule.ModuleId, typeof(MonitorModule).Assembly, "WindowsTools.Modules.Monitor"));

        var power = new PowerMonitorService(new StubPowerSource());
        await power.StartAsync();

        await using var widgets = new MonitorWidgetsService(power, localization, settingsStore, hub);

        await widgets.StartAsync(CancellationToken.None);
        Assert.True(widgets.IsPinned(PinnedMetricId.MemoryLoad));
        Assert.DoesNotContain(hub.Activities, a => a.Id == MonitorWidgetsService.IslandActivityId);

        await widgets.SetIslandWidgetAsync(true, PinnedMetricId.BatteryCharge);
        Assert.Contains(hub.Activities, a => a.Id == MonitorWidgetsService.IslandActivityId);

        await widgets.ToggleFlyoutPinAsync(PinnedMetricId.MemoryLoad);
        Assert.False(widgets.IsPinned(PinnedMetricId.MemoryLoad));

        await widgets.StopAsync();
        Assert.DoesNotContain(hub.Activities, a => a.Id == MonitorWidgetsService.IslandActivityId);

        await using var reloaded = new MonitorWidgetsService(power, localization, settingsStore, hub);
        await reloaded.StartAsync(CancellationToken.None);
        Assert.False(reloaded.IsPinned(PinnedMetricId.MemoryLoad));
        Assert.True(reloaded.Settings.PublishToIsland);
        await reloaded.StopAsync();
        power.Stop();
    }

    /// <summary>Verifies desktop systems without battery telemetry still publish clear fallback labels when Battery or Power is pinned.</summary>
    [Fact]
    public async Task PublishesUnavailableFallbackForBatteryAndPowerOnDesktop()
    {
        var hub = new ActivityHub();
        var settingsStore = new FakeSettingsStore();
        var localization = new LocalizationService(settingsStore, () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        localization.RegisterProvider(
            new ReswStringResourceProvider(MonitorModule.ModuleId, typeof(MonitorModule).Assembly, "WindowsTools.Modules.Monitor"));

        var power = new PowerMonitorService(new DesktopNoBatteryPowerSource());
        await power.StartAsync();

        await using var widgets = new MonitorWidgetsService(power, localization, settingsStore, hub);
        await widgets.StartAsync(CancellationToken.None);

        Assert.True(widgets.IsPinned(PinnedMetricId.BatteryCharge));
        await widgets.ToggleFlyoutPinAsync(PinnedMetricId.PowerRate);
        Assert.True(widgets.IsPinned(PinnedMetricId.PowerRate));

        await widgets.SetIslandWidgetAsync(true, PinnedMetricId.PowerRate);
        var activity = Assert.Single(hub.Activities, a => a.Id == MonitorWidgetsService.IslandActivityId);
        Assert.Contains("No battery", activity.Title, StringComparison.Ordinal);

        await widgets.StopAsync();
        power.Stop();
    }

    private sealed class DesktopNoBatteryPowerSource : IPowerTelemetrySource
    {
        public event EventHandler? TelemetryChanged { add { } remove { } }
        public void StartObserving() { }
        public void StopObserving() { }

        public Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct) =>
            Task.FromResult(new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(true, false, false, false, null, null),
                BatteryDetailsSnapshot.FromMeasurements(null, null, null, null)));

        public void Dispose() { }
    }

    private sealed class StubPowerSource : IPowerTelemetrySource
    {
        public event EventHandler? TelemetryChanged { add { } remove { } }
        public void StartObserving() { }
        public void StopObserving() { }

        public Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct) =>
            Task.FromResult(new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(true, true, false, false, 88, null),
                BatteryDetailsSnapshot.FromMeasurements(12_000, 50_000, 48_000, 40_000)));

        public void Dispose() { }
    }

    private sealed class FakeSettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _store = [];
        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default) where T : class =>
            Task.FromResult(_store.TryGetValue(sectionId, out var val) && val is T typed ? typed : defaultValue);

        public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default) where T : class
        {
            _store[sectionId] = value;
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
            return Task.CompletedTask;
        }
    }
}
