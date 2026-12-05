using WindowsTools.Interop;

namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Coordinates on-demand reads and updates for system power mode and battery telemetry.
/// </summary>
public sealed class PowerMonitorService : IDisposable
{
    private readonly IPowerStatusInterop _powerInterop;
    private readonly IBatteryReportReader _batteryReader;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private PowerStatusSnapshot _latestSnapshot = PowerStatusSnapshot.Empty;
    private bool _disposed;

    /// <inheritdoc/>
    public PowerMonitorService(
        IPowerStatusInterop powerInterop,
        IBatteryReportReader batteryReader)
    {
        ArgumentNullException.ThrowIfNull(powerInterop);
        ArgumentNullException.ThrowIfNull(batteryReader);

        _powerInterop = powerInterop;
        _batteryReader = batteryReader;
    }

    /// <summary>
    /// Raised when <see cref="LatestSnapshot"/> has been updated.
    /// </summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>
    /// Gets the latest combined system power and battery telemetry snapshot.
    /// </summary>
    public PowerStatusSnapshot LatestSnapshot => Volatile.Read(ref _latestSnapshot);

    /// <summary>
    /// Refreshes system power and battery telemetry asynchronously without blocking the UI thread.
    /// </summary>
    public async Task<PowerStatusSnapshot> RefreshAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var system = await Task.Run(_powerInterop.GetSystemPowerStatus, ct).ConfigureAwait(false);
            var battery = system.HasBattery
                ? await _batteryReader.ReadBatteryDetailsAsync(ct).ConfigureAwait(false)
                : BatteryDetailsSnapshot.Empty;

            var combined = new PowerStatusSnapshot(system, battery);
            Volatile.Write(ref _latestSnapshot, combined);
        }
        finally
        {
            _refreshLock.Release();
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
        return Volatile.Read(ref _latestSnapshot);
    }

    /// <summary>
    /// Attempts to activate <paramref name="plan"/> and immediately refreshes the snapshot.
    /// </summary>
    public async Task<bool> SetPowerPlanAsync(PowerPlanKind plan, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        var applied = await Task.Run(() => _powerInterop.TrySetPowerPlan(plan), ct).ConfigureAwait(false);
        await RefreshAsync(ct).ConfigureAwait(false);
        return applied;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _refreshLock.Dispose();
    }
}
