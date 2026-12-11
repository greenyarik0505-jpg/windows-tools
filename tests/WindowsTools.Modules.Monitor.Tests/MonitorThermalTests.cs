using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Power;
using WindowsTools.Modules.Monitor.Thermal;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Tests graceful thermal degradation without elevation, sensor rendering, and tray numeric badge updates.</summary>
public sealed class MonitorThermalTests
{
    /// <summary>Verifies non-admin fallback returns unavailable cleanly and elevated helper updates sensors and tray badge.</summary>
    [Fact]
    public async Task DegradesWithoutHelperAndPublishesThermalBadgeWhenAvailable()
    {
        var tray = new TrayHost();
        var power = new PowerMonitorService(new StubPowerSource());
        await power.StartAsync();

        var source = new FakeThermalSource { Snapshot = SystemThermalSnapshot.Unavailable };
        await using var service = new ThermalMonitorService(source, power, tray);
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.LatestSnapshot.HelperAvailable);
        Assert.Null(tray.BadgeText);

        await service.SetBadgeMetricAsync(TrayBadgeMetric.BatteryPercent);
        Assert.Equal("74%", tray.BadgeText);

        source.Snapshot = new SystemThermalSnapshot(
            HelperAvailable: true,
            RequiresElevation: false,
            [new ThermalSensorReading("cpu", "CPU", ThermalSensorKind.Cpu, 68.4, "°C")],
            DateTimeOffset.UtcNow);
        await service.SetBadgeMetricAsync(TrayBadgeMetric.TemperatureC);
        Assert.Equal("68", tray.BadgeText);

        await service.StopAsync();
        power.Stop();
        Assert.Null(tray.BadgeText);
    }

    private sealed class FakeThermalSource : ISystemThermalSource
    {
        public SystemThermalSnapshot Snapshot { get; set; } = SystemThermalSnapshot.Unavailable;
        public Task<SystemThermalSnapshot> ReadSnapshotAsync(CancellationToken ct = default) => Task.FromResult(Snapshot);
    }

    private sealed class StubPowerSource : IPowerTelemetrySource
    {
        public event EventHandler? TelemetryChanged { add { } remove { } }
        public void StartObserving() { }
        public void StopObserving() { }

        public Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct) =>
            Task.FromResult(new PowerStatusSnapshot(
                SystemPowerSnapshot.FromStatusFlags(true, false, false, false, 74, null),
                BatteryDetailsSnapshot.FromMeasurements(-8_000, 50_000, 45_000, 30_000)));

        public void Dispose() { }
    }
}
