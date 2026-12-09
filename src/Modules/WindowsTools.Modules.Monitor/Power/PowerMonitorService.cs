namespace WindowsTools.Modules.Monitor.Power;

/// <summary>
/// Coordinates event-driven and on-demand reads for system power mode and battery telemetry.
/// </summary>
public sealed class PowerMonitorService : IDisposable
{
    private readonly IPowerTelemetrySource _telemetrySource;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private PowerStatusSnapshot _latestSnapshot = PowerStatusSnapshot.Empty;
    private bool _started;
    private bool _disposed;

    /// <inheritdoc/>
    public PowerMonitorService(IPowerTelemetrySource telemetrySource)
    {
        ArgumentNullException.ThrowIfNull(telemetrySource);
        _telemetrySource = telemetrySource;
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
    /// Starts observing system power events and performs an initial telemetry read.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        if (!_started)
        {
            _started = true;
            _telemetrySource.TelemetryChanged += OnSourceTelemetryChanged;
            _telemetrySource.StartObserving();
        }

        await RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops observing system power events cleanly.
    /// </summary>
    public void Stop()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _telemetrySource.TelemetryChanged -= OnSourceTelemetryChanged;
        _telemetrySource.StopObserving();
    }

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

            var combined = await _telemetrySource.ReadSnapshotAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _latestSnapshot, combined);
        }
        finally
        {
            _refreshLock.Release();
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
        return Volatile.Read(ref _latestSnapshot);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _refreshLock.Dispose();
    }

    private void OnSourceTelemetryChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_started)
        {
            return;
        }

        _ = RefreshSafelyAsync();
    }

    private async Task RefreshSafelyAsync()
    {
        try
        {
            await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
        }
    }
}
