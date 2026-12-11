using System.Runtime.InteropServices;
using Windows.Devices.Power;
using Windows.Foundation;
using Windows.System.Power;

namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Event-driven WinRT implementation of <see cref="IPowerTelemetrySource"/> backed by
/// <see cref="PowerManager"/> and <see cref="Battery.AggregateBattery"/> with zero background polling.
/// </summary>
public sealed class WindowsPowerTelemetrySource : IPowerTelemetrySource
{
    private readonly Lock _gate = new();
    private bool _started;
    private bool _disposed;
    private TypedEventHandler<Battery, object>? _batteryReportHandler;

    /// <inheritdoc />
    public event EventHandler? TelemetryChanged;

    /// <inheritdoc />
    public void StartObserving()
    {
        lock (_gate)
        {
            if (_disposed || _started)
            {
                return;
            }

            _started = true;
            try
            {
                PowerManager.BatteryStatusChanged += OnPowerManagerChanged;
                PowerManager.PowerSupplyStatusChanged += OnPowerManagerChanged;
                PowerManager.EnergySaverStatusChanged += OnPowerManagerChanged;
                PowerManager.RemainingChargePercentChanged += OnPowerManagerChanged;
                PowerManager.RemainingDischargeTimeChanged += OnPowerManagerChanged;

                _batteryReportHandler = OnBatteryReportUpdated;
                Battery.AggregateBattery.ReportUpdated += _batteryReportHandler;
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }
    }

    /// <inheritdoc />
    public void StopObserving()
    {
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            DetachEventsLocked();
        }
    }

    /// <inheritdoc />
    public Task<PowerStatusSnapshot> ReadSnapshotAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var batteryStatus = PowerManager.BatteryStatus;
            var supplyStatus = PowerManager.PowerSupplyStatus;
            var energySaver = PowerManager.EnergySaverStatus;

            var hasBattery = batteryStatus != BatteryStatus.NotPresent;
            var isOnAc = supplyStatus != PowerSupplyStatus.NotPresent;
            var isCharging = batteryStatus == BatteryStatus.Charging;
            var isEnergySaver = energySaver == EnergySaverStatus.On;

            int? chargePercent = hasBattery ? PowerManager.RemainingChargePercent : null;
            TimeSpan? remainingDischarge = hasBattery ? PowerManager.RemainingDischargeTime : null;

            var system = SystemPowerSnapshot.FromStatusFlags(
                hasBattery,
                isOnAc,
                isCharging,
                isEnergySaver,
                chargePercent,
                remainingDischarge);

            var battery = BatteryDetailsSnapshot.Empty;
            if (hasBattery)
            {
                var report = Battery.AggregateBattery.GetReport();
                battery = BatteryDetailsSnapshot.FromMeasurements(
                    report.ChargeRateInMilliwatts,
                    report.DesignCapacityInMilliwattHours,
                    report.FullChargeCapacityInMilliwattHours,
                    report.RemainingCapacityInMilliwattHours);
            }

            return Task.FromResult(new PowerStatusSnapshot(system, battery));
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Task.FromResult(PowerStatusSnapshot.Empty);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _started = false;
            DetachEventsLocked();
        }
    }

    private void DetachEventsLocked()
    {
        try
        {
            PowerManager.BatteryStatusChanged -= OnPowerManagerChanged;
            PowerManager.PowerSupplyStatusChanged -= OnPowerManagerChanged;
            PowerManager.EnergySaverStatusChanged -= OnPowerManagerChanged;
            PowerManager.RemainingChargePercentChanged -= OnPowerManagerChanged;
            PowerManager.RemainingDischargeTimeChanged -= OnPowerManagerChanged;

            if (_batteryReportHandler is not null)
            {
                Battery.AggregateBattery.ReportUpdated -= _batteryReportHandler;
                _batteryReportHandler = null;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
        }
    }

    private void OnPowerManagerChanged(object? sender, object e)
    {
        TelemetryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnBatteryReportUpdated(Battery sender, object args)
    {
        TelemetryChanged?.Invoke(this, EventArgs.Empty);
    }
}
