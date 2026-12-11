using WindowsTools.Core.Telemetry;
using WindowsTools.Modules.Monitor.Fans;
using Xunit;

namespace WindowsTools.Modules.Monitor.Tests;

/// <summary>Tests safe fan speed floor, overheat emergency auto-revert, exit reset, and unsupported hardware hiding.</summary>
public sealed class MonitorFanTests
{
    /// <summary>Verifies safety floor clamp, linear curve interpolation, and emergency >=85C return to Auto.</summary>
    [Fact]
    public void EnforcesSafeFloorInterpolatesCurveAndEmergencyOverheatAutoRevert()
    {
        var manual = new FanControlSettings { Mode = FanControlMode.ManualPercent, ManualDutyPercent = 5 };
        var safeManual = FanCurveEvaluator.Evaluate(manual, 50);
        Assert.False(safeManual.ReturnToSystemAuto);
        Assert.Equal(FanCurveEvaluator.MinSafeDutyPercent, safeManual.TargetDutyPercent);

        var curve = new FanControlSettings { Mode = FanControlMode.TemperatureCurve };
        var mid = FanCurveEvaluator.Evaluate(curve, 60);
        Assert.Equal(55, mid.TargetDutyPercent);

        var emergency = FanCurveEvaluator.Evaluate(manual, 86);
        Assert.True(emergency.ReturnToSystemAuto);
        Assert.True(emergency.EmergencyThermalOverride);
    }

    /// <summary>Verifies unsupported hardware stays hidden cleanly and StopAsync restores system Auto control.</summary>
    [Fact]
    public async Task HidesWhenUnsupportedAndReturnsToSystemAutoOnStop()
    {
        var applied = new List<FanTargetCommand>();
        var source = new FakeThermalSource { Snapshot = SystemThermalSnapshot.Unavailable };
        await using var service = new FanControlService(source, applyCommand: cmd => applied.Add(cmd));
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.IsHardwareSupported);

        source.Snapshot = new SystemThermalSnapshot(
            HelperAvailable: true,
            RequiresElevation: false,
            [
                new ThermalSensorReading("cpu", "CPU", ThermalSensorKind.Cpu, 60, "°C"),
                new ThermalSensorReading("fan1", "Chassis Fan", ThermalSensorKind.FanRpm, 1200, "RPM")
            ],
            DateTimeOffset.UtcNow);
        await service.RefreshAsync();
        await service.UpdateSettingsAsync(FanControlMode.ManualPercent, 65);
        Assert.True(service.IsHardwareSupported);
        Assert.Equal(65, applied[^1].TargetDutyPercent);

        await service.StopAsync();
        Assert.True(applied[^1].ReturnToSystemAuto);
    }

    private sealed class FakeThermalSource : ISystemThermalSource
    {
        public SystemThermalSnapshot Snapshot { get; set; } = SystemThermalSnapshot.Unavailable;
        public Task<SystemThermalSnapshot> ReadSnapshotAsync(CancellationToken ct = default) => Task.FromResult(Snapshot);
    }
}
