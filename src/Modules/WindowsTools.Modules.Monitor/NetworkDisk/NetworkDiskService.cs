using System.Net.NetworkInformation;

namespace WindowsTools.Modules.Monitor.NetworkDisk;

/// <summary>Captures active network adapter counters and mounted drive capacities.</summary>
public interface INetworkDiskSource
{
    /// <summary>Captures a raw network and drive sample, or <see langword="null"/> if telemetry fails.</summary>
    RawNetworkDiskSample? CaptureSample();
}

/// <summary>Standard .NET adapter and drive reader requiring no admin rights or P/Invoke.</summary>
internal sealed class WindowsNetworkDiskSource : INetworkDiskSource
{
    private readonly TimeProvider _timeProvider;

    public WindowsNetworkDiskSource(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    public RawNetworkDiskSample? CaptureSample()
    {
        var adapters = ReadAdapters();
        var drives = ReadDrives();
        return new RawNetworkDiskSample(_timeProvider.GetUtcNow(), adapters, drives);
    }

    private static List<NetworkAdapterSample> ReadAdapters()
    {
        var result = new List<NetworkAdapterSample>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                try
                {
                    var stats = nic.GetIPStatistics();
                    result.Add(new NetworkAdapterSample(nic.Id, nic.Name, stats.BytesReceived, stats.BytesSent));
                }
                catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
                {
                    // Skip transiently disconnecting adapters cleanly.
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return [];
        }

        return result;
    }

    private static List<DiskVolumeSample> ReadDrives()
    {
        var result = new List<DiskVolumeSample>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady)
                    {
                        continue;
                    }

                    result.Add(new DiskVolumeSample(
                        drive.Name,
                        drive.VolumeLabel ?? string.Empty,
                        drive.DriveType,
                        drive.AvailableFreeSpace,
                        drive.TotalSize));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip ejecting or unmounted drives safely.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return result;
    }
}

/// <summary>
/// On-demand network throughput and mounted storage monitor that polls only while visible.
/// </summary>
public sealed class NetworkDiskService : IDisposable
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(1);

    private readonly INetworkDiskSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();

    private ITimer? _pollTimer;
    private RawNetworkDiskSample? _previousRaw;
    private RawNetworkDiskSample? _latestRaw;
    private string? _selectedAdapterId;
    private NetworkDiskSnapshot _latest = NetworkDiskSnapshot.Empty;
    private int _activeViewers;
    private bool _disposed;

    /// <inheritdoc/>
    public NetworkDiskService(INetworkDiskSource source, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Occurs when <see cref="LatestSnapshot"/> updates.</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>Gets whether background polling is active for a visible flyout.</summary>
    public bool IsPolling { get { lock (_sync) { return _pollTimer is not null; } } }

    /// <summary>Gets the most recent network and disk snapshot.</summary>
    public NetworkDiskSnapshot LatestSnapshot { get { lock (_sync) { return _latest; } } }

    /// <summary>Selects a specific adapter ID, or <see langword="null"/> for all adapters.</summary>
    public void SelectAdapter(string? adapterId)
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _selectedAdapterId = string.IsNullOrWhiteSpace(adapterId) ? null : adapterId;
            if (_latestRaw is not null)
            {
                _latest = NetworkDiskCalculator.ComputeSnapshot(_previousRaw, _latestRaw, _selectedAdapterId);
            }
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Starts or stops 1s polling based on visible flyout presence.</summary>
    public void SetViewerActive(bool isVisible, bool sampleSynchronously = true)
    {
        var shouldSample = false;
        lock (_sync)
        {
            if (_disposed) { return; }
            _activeViewers = isVisible ? _activeViewers + 1 : Math.Max(0, _activeViewers - 1);
            if (_activeViewers > 0 && _pollTimer is null)
            {
                var dueTime = sampleSynchronously ? _pollInterval : TimeSpan.FromMilliseconds(1);
                _pollTimer = _timeProvider.CreateTimer(static s => ((NetworkDiskService)s!).OnTimerTick(), this, dueTime, _pollInterval);
                shouldSample = sampleSynchronously;
            }
            else if (_activeViewers == 0 && _pollTimer is not null)
            {
                _pollTimer.Dispose();
                _pollTimer = null;
            }
        }

        if (shouldSample) { SampleNow(); }
    }

    private void OnTimerTick()
    {
        try
        {
            SampleNow();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    /// <summary>Captures a new sample immediately.</summary>
    public void SampleNow()
    {
        lock (_sync) { if (_disposed) { return; } }
        var current = _source.CaptureSample();
        if (current is null) { return; }

        lock (_sync)
        {
            if (_disposed) { return; }
            _previousRaw = _latestRaw;
            _latestRaw = current;
            _latest = NetworkDiskCalculator.ComputeSnapshot(_previousRaw, _latestRaw, _selectedAdapterId);
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops polling and drops cached baselines when the module stops.</summary>
    public void Stop()
    {
        lock (_sync)
        {
            _activeViewers = 0;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _previousRaw = null;
            _latestRaw = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _disposed = true;
            _activeViewers = 0;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _previousRaw = null;
            _latestRaw = null;
        }
    }
}
