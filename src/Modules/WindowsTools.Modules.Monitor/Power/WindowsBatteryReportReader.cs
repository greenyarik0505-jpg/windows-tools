using System.Runtime.InteropServices;
using Windows.Devices.Power;

namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Reads aggregate battery capacity, charge rate, and wear metrics via <see cref="Battery.AggregateBattery"/>.
/// </summary>
public sealed class WindowsBatteryReportReader : IBatteryReportReader
{
    /// <inheritdoc />
    public Task<BatteryDetailsSnapshot> ReadBatteryDetailsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var report = Battery.AggregateBattery.GetReport();
            var snapshot = BatteryDetailsSnapshot.FromMeasurements(
                report.ChargeRateInMilliwatts,
                report.DesignCapacityInMilliwattHours,
                report.FullChargeCapacityInMilliwattHours,
                report.RemainingCapacityInMilliwattHours);

            return Task.FromResult(snapshot);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Task.FromResult(BatteryDetailsSnapshot.Empty);
        }
    }
}
