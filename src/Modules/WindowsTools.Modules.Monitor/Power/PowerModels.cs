using WindowsTools.Interop;

namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Detailed battery health and power telemetry obtained from battery hardware reports.
/// </summary>
public sealed record BatteryDetailsSnapshot(
    bool IsAvailable,
    double? PowerWatts,
    int? DesignCapacityMwh,
    int? FullChargeCapacityMwh,
    int? RemainingCapacityMwh,
    TimeSpan? TimeToFullCharge,
    TimeSpan? EstimatedDischargeTime,
    double? HealthPercent,
    double? WearPercent)
{
    /// <summary>
    /// Empty snapshot used when no hardware battery report is present.
    /// </summary>
    public static BatteryDetailsSnapshot Empty { get; } = new(
        IsAvailable: false,
        PowerWatts: null,
        DesignCapacityMwh: null,
        FullChargeCapacityMwh: null,
        RemainingCapacityMwh: null,
        TimeToFullCharge: null,
        EstimatedDischargeTime: null,
        HealthPercent: null,
        WearPercent: null);

    /// <summary>
    /// Computes normalized health and wear metrics from raw capacity and rate measurements.
    /// </summary>
    public static BatteryDetailsSnapshot FromMeasurements(
        int? chargeRateMw,
        int? designCapacityMwh,
        int? fullChargeCapacityMwh,
        int? remainingCapacityMwh)
    {
        if (chargeRateMw is null &&
            designCapacityMwh is null &&
            fullChargeCapacityMwh is null &&
            remainingCapacityMwh is null)
        {
            return Empty;
        }

        double? powerWatts = chargeRateMw is int mw ? mw / 1000.0 : null;
        double? healthPercent = null;
        double? wearPercent = null;

        if (designCapacityMwh is int design && design > 0 &&
            fullChargeCapacityMwh is int full && full >= 0)
        {
            var clampedHealth = Math.Clamp((double)full / design * 100.0, 0.0, 100.0);
            healthPercent = Math.Round(clampedHealth, 1);
            wearPercent = Math.Round(100.0 - clampedHealth, 1);
        }

        TimeSpan? timeToFull = null;
        if (chargeRateMw is int chargingMw && chargingMw > 0 &&
            fullChargeCapacityMwh is int fullCap &&
            remainingCapacityMwh is int remCap &&
            fullCap > remCap)
        {
            var hours = (double)(fullCap - remCap) / chargingMw;
            if (hours is > 0 and < 100)
            {
                timeToFull = TimeSpan.FromHours(hours);
            }
        }

        TimeSpan? dischargeTime = null;
        if (chargeRateMw is int dischargingMw && dischargingMw < 0 &&
            remainingCapacityMwh is int remDischarge && remDischarge > 0)
        {
            var hours = (double)remDischarge / Math.Abs(dischargingMw);
            if (hours is > 0 and < 100)
            {
                dischargeTime = TimeSpan.FromHours(hours);
            }
        }

        return new BatteryDetailsSnapshot(
            IsAvailable: true,
            PowerWatts: powerWatts,
            DesignCapacityMwh: designCapacityMwh,
            FullChargeCapacityMwh: fullChargeCapacityMwh,
            RemainingCapacityMwh: remainingCapacityMwh,
            TimeToFullCharge: timeToFull,
            EstimatedDischargeTime: dischargeTime,
            HealthPercent: healthPercent,
            WearPercent: wearPercent);
    }
}

/// <summary>
/// Combined system power mode and battery telemetry snapshot displayed by Monitor.
/// </summary>
public sealed record PowerStatusSnapshot(
    SystemPowerSnapshot System,
    BatteryDetailsSnapshot Battery)
{
    /// <summary>
    /// Empty initial snapshot.
    /// </summary>
    public static PowerStatusSnapshot Empty { get; } = new(SystemPowerSnapshot.Unknown, BatteryDetailsSnapshot.Empty);

    /// <summary>
    /// Gets whether battery telemetry should be visible (hidden on desktop PCs without a battery).
    /// </summary>
    public bool ShouldShowBatteryDetails => System.HasBattery;

    /// <summary>
    /// Gets the best available remaining discharge duration or time-to-full-charge estimate.
    /// </summary>
    public TimeSpan? EffectiveTimeEstimate => System.IsCharging
        ? Battery.TimeToFullCharge
        : System.TimeRemaining ?? Battery.EstimatedDischargeTime;
}

/// <summary>
/// Reads detailed battery hardware telemetry.
/// </summary>
public interface IBatteryReportReader
{
    /// <summary>
    /// Reads the latest aggregate battery telemetry asynchronously.
    /// </summary>
    Task<BatteryDetailsSnapshot> ReadBatteryDetailsAsync(CancellationToken ct);
}
