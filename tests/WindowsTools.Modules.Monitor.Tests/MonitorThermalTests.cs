using System.Security.Principal;
using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Power;
using WindowsTools.Modules.Monitor.Thermal;
using WindowsTools.ThermalHelper;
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

    /// <summary>Verifies CLI option parsing and helper launch argument formatting.</summary>
    [Fact]
    public void ParsesHelperCliArgumentsAndFormatsLaunchArgs()
    {
        var launchArgs = ThermalMonitorService.BuildHelperLaunchArguments(4242, "S-1-5-21-100");
        Assert.Equal("--parent-pid 4242 --client-sid \"S-1-5-21-100\"", launchArgs);

        var parsed = ThermalHelperCliParser.Parse(["--pipe", "CustomPipe", "--parent-pid", "4242", "--client-sid", "S-1-5-21-100"]);
        Assert.Equal("CustomPipe", parsed.PipeName);
        Assert.Equal(4242, parsed.ParentPid);
        Assert.Equal("S-1-5-21-100", parsed.ClientSid);
    }

    /// <summary>Verifies ACPI and Kelvin temperature conversions filter implausible values.</summary>
    [Fact]
    public void ConvertsThermalReadingsAndRejectsInvalidValues()
    {
        Assert.True(ThermalTemperatureConverter.TryKelvinTenthsToCelsius(3201, out var acpiC));
        Assert.Equal(47.0, acpiC);
        Assert.False(ThermalTemperatureConverter.TryKelvinTenthsToCelsius(0, out _));

        Assert.True(ThermalTemperatureConverter.TryKelvinOrCelsiusToCelsius(318.15, out var perfC));
        Assert.Equal(45.0, perfC);
        Assert.False(ThermalTemperatureConverter.TryKelvinOrCelsiusToCelsius(5000, out _));

        Assert.True(ThermalTemperatureConverter.TryStorageTempToCelsius((byte)39, out var ssdC));
        Assert.Equal(39.0, ssdC);
        Assert.False(ThermalTemperatureConverter.TryStorageTempToCelsius((byte)0, out _));
    }

    /// <summary>Verifies real named-pipe IPC between ThermalPipeServer and NamedPipeThermalSource.</summary>
    [Fact]
    public async Task ServesSnapshotsOverUserScopedNamedPipe()
    {
        var pipeName = $"wt-thermal-test-{Guid.NewGuid():N}";
        var stubSource = new FakeThermalSource
        {
            Snapshot = new SystemThermalSnapshot(
                HelperAvailable: true,
                RequiresElevation: false,
                [new ThermalSensorReading("tz0", "CPU Package", ThermalSensorKind.Cpu, 61.5, "°C")],
                DateTimeOffset.UtcNow)
        };

        var sid = WindowsIdentity.GetCurrent().User?.Value;
        using var server = new ThermalPipeServer(stubSource, pipeName, sid);
        using var cts = new CancellationTokenSource();
        var runTask = server.RunAsync(cts.Token);

        var client = new NamedPipeThermalSource(pipeName);
        var received = await client.ReadSnapshotAsync();

        await cts.CancelAsync();
        try
        {
            await runTask;
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation once test stops server loop.
        }

        Assert.True(received.HelperAvailable);
        Assert.False(received.RequiresElevation);
        Assert.Single(received.Readings);
        Assert.Equal("CPU Package", received.Readings[0].Name);
        Assert.Equal(61.5, received.Readings[0].Value);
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
