using System.Runtime.InteropServices;
using Windows.System.Diagnostics;

namespace WindowsTools.Modules.Monitor.SystemMetrics;

/// <summary>Reads system CPU, physical memory, and per-process resource snapshots.</summary>
public interface ISystemMetricsSource
{
    /// <summary>Captures current cumulative CPU, memory, and process metrics, or <see langword="null"/> if unavailable.</summary>
    RawSystemMetricsSample? CaptureSample();
}

/// <summary>WinRT <see cref="SystemDiagnosticInfo"/> and <see cref="ProcessDiagnosticInfo"/> telemetry reader requiring no admin rights.</summary>
internal sealed class WindowsSystemMetricsSource : ISystemMetricsSource
{
    private readonly TimeProvider _timeProvider;

    public WindowsSystemMetricsSource(TimeProvider? timeProvider = null) =>
        _timeProvider = timeProvider ?? TimeProvider.System;

    public RawSystemMetricsSample? CaptureSample()
    {
        try
        {
            var sys = SystemDiagnosticInfo.GetForCurrentSystem();
            var cpu = sys.CpuUsage.GetReport();
            var mem = sys.MemoryUsage.GetReport();

            var processes = new List<ProcessMetricsSample>();
            foreach (var proc in ProcessDiagnosticInfo.GetForProcesses())
            {
                if (TryCaptureProcess(proc) is { } sample)
                {
                    processes.Add(sample);
                }
            }

            return new RawSystemMetricsSample(
                _timeProvider.GetUtcNow(),
                new CpuTimesSample(cpu.KernelTime, cpu.UserTime, cpu.IdleTime),
                checked((long)mem.TotalPhysicalSizeInBytes),
                checked((long)mem.AvailableSizeInBytes),
                processes);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    // GetReport() returns null for processes we may not query (protected, elevated or already exited),
    // and any per-process failure must only drop that process, not the whole sample.
    private static ProcessMetricsSample? TryCaptureProcess(ProcessDiagnosticInfo proc)
    {
        try
        {
            var pCpu = proc.CpuUsage?.GetReport();
            var pMem = proc.MemoryUsage?.GetReport();
            if (pCpu is null || pMem is null)
            {
                return null;
            }

            var name = string.IsNullOrWhiteSpace(proc.ExecutableFileName)
                ? $"PID {proc.ProcessId}"
                : Path.GetFileNameWithoutExtension(proc.ExecutableFileName);
            return new ProcessMetricsSample(
                proc.ProcessId,
                name,
                pCpu.KernelTime + pCpu.UserTime,
                checked((long)pMem.WorkingSetSizeInBytes));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException or OverflowException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// On-demand CPU, RAM, and top-process monitor that polls only while at least one visible flyout viewer watches it.
/// </summary>
public sealed class SystemMetricsService : IDisposable
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(1);

    private readonly ISystemMetricsSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly int _logicalProcessors;
    private readonly object _sync = new();

    private ITimer? _pollTimer;
    private RawSystemMetricsSample? _lastRaw;
    private SystemMetricsSnapshot _latest = SystemMetricsSnapshot.Empty;
    private int _activeViewers;
    private bool _disposed;

    /// <inheritdoc/>
    public SystemMetricsService(
        ISystemMetricsSource source,
        TimeProvider? timeProvider = null,
        int? logicalProcessors = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logicalProcessors = Math.Max(1, logicalProcessors ?? Environment.ProcessorCount);
    }

    /// <summary>Occurs when a new <see cref="LatestSnapshot"/> is sampled.</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>Gets whether background polling is currently active for an open viewer.</summary>
    public bool IsPolling { get { lock (_sync) { return _pollTimer is not null; } } }

    /// <summary>Gets the most recently calculated CPU, memory, and top-process snapshot.</summary>
    public SystemMetricsSnapshot LatestSnapshot { get { lock (_sync) { return _latest; } } }

    /// <summary>Notifies the service whether a visible UI surface is currently observing metrics.</summary>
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
                _pollTimer = _timeProvider.CreateTimer(static s => ((SystemMetricsService)s!).OnTimerTick(), this, dueTime, _pollInterval);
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

    /// <summary>Forces an immediate telemetry sample without waiting for the timer tick.</summary>
    public void SampleNow()
    {
        RawSystemMetricsSample? current;
        lock (_sync)
        {
            if (_disposed) { return; }
        }

        current = _source.CaptureSample();
        if (current is null) { return; }

        lock (_sync)
        {
            if (_disposed) { return; }
            _latest = SystemMetricsCalculator.ComputeSnapshot(_lastRaw, current, _logicalProcessors);
            _lastRaw = current;
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    // An exception escaping a thread-pool timer callback terminates the whole app, so a failed
    // tick is dropped and the next one simply tries again.
    private void OnTimerTick()
    {
        try
        {
            SampleNow();
        }
#pragma warning disable CA1031 // Any failure here would crash the tray app; skipping one sample is the safe outcome.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Stops polling immediately (called when the module stops).</summary>
    public void Stop()
    {
        lock (_sync)
        {
            _activeViewers = 0;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _lastRaw = null;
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
            _lastRaw = null;
        }
    }
}
