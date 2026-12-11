namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Effective Windows power mode summary reported by <see cref="IPowerTelemetrySource"/>.
/// </summary>
public enum PowerEfficiencyMode
{
    /// <inheritdoc/>
    Standard = 0,
    /// <inheritdoc/>
    EnergySaver = 1
}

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
    /// Computes normalized health, wear, and charge/discharge duration metrics from raw hardware counters.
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
/// Parsed system power state independent of WinRT runtime handles.
/// </summary>
public sealed record SystemPowerSnapshot(
    bool HasBattery,
    bool IsOnAcPower,
    bool IsCharging,
    bool IsEnergySaverOn,
    int? ChargePercent,
    TimeSpan? TimeRemaining,
    PowerEfficiencyMode PowerMode)
{
    /// <summary>
    /// Unknown/initial power status snapshot.
    /// </summary>
    public static SystemPowerSnapshot Unknown { get; } = new(
        HasBattery: false,
        IsOnAcPower: true,
        IsCharging: false,
        IsEnergySaverOn: false,
        ChargePercent: null,
        TimeRemaining: null,
        PowerMode: PowerEfficiencyMode.Standard);

    /// <summary>
    /// Normalizes raw power manager status flags and timings cleanly.
    /// </summary>
    public static SystemPowerSnapshot FromStatusFlags(
        bool hasBattery,
        bool isOnAcPower,
        bool isCharging,
        bool isEnergySaverOn,
        int? chargePercent,
        TimeSpan? remainingDischargeTime)
    {
        int? clampedCharge = hasBattery && chargePercent is int pct
            ? Math.Clamp(pct, 0, 100)
            : null;

        TimeSpan? normalizedRemaining = null;
        if (hasBattery &&
            !isCharging &&
            !isOnAcPower &&
            remainingDischargeTime is TimeSpan raw &&
            raw > TimeSpan.Zero &&
            raw < TimeSpan.FromDays(7))
        {
            normalizedRemaining = raw;
        }

        var mode = isEnergySaverOn
            ? PowerEfficiencyMode.EnergySaver
            : PowerEfficiencyMode.Standard;

        return new SystemPowerSnapshot(
            HasBattery: hasBattery,
            IsOnAcPower: isOnAcPower,
            IsCharging: hasBattery && isCharging,
            IsEnergySaverOn: isEnergySaverOn,
            ChargePercent: clampedCharge,
            TimeRemaining: normalizedRemaining,
            PowerMode: mode);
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
/// Event-driven telemetry source for Windows power and battery state.
/// </summary>
public interface IPowerTelemetrySource : IDisposable
{
    /// <summary>
    /// Raised when Windows reports a power supply, battery, charge, or energy-saver change.
    /// </summary>
    event EventHandler? TelemetryChanged;

    /// <summary>
    /// Subscribes to system power events.
    /// </summary>
    void StartObserving();

    /// <summary>
    /// Unsubscribes from all system power events so disabled modules consume zero resources.
    /// </summary>
    void StopObserving();

    /// <summary>
    /// Reads the latest combined power and battery snapshot.
    /// </summary>
    Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct);
}
