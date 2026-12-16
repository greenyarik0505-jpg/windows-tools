using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Devices.Display.Core;

namespace WindowsTools.Modules.Monitor.Gpu;

/// <summary>Discovers GPU adapters and captures performance/memory telemetry.</summary>
public interface IGpuMetricsSource
{
    /// <summary>Discovers active hardware GPU adapters (excluding Basic Render Driver when real adapters exist).</summary>
    IReadOnlyList<GpuAdapterInfo> DiscoverAdapters();

    /// <summary>Captures current GPU engine ticks and VRAM usage snapshot, or <see langword="null"/> if unavailable.</summary>
    RawGpuSample? CaptureSample();
}

/// <summary>Windows DisplayManager + Registry Perflib GPU telemetry reader requiring no admin rights or P/Invoke.</summary>
internal sealed class WindowsGpuMetricsSource : IGpuMetricsSource
{
    private const string _perflibKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib\009";
    private readonly TimeProvider _timeProvider;
    private readonly Lazy<GpuPerfCounterIds?> _counterIds;

    public WindowsGpuMetricsSource(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _counterIds = new Lazy<GpuPerfCounterIds?>(ResolveCounterIds);
    }

    public IReadOnlyList<GpuAdapterInfo> DiscoverAdapters()
    {
        var list = new List<GpuAdapterInfo>();
        try
        {
            using var dm = DisplayManager.Create(DisplayManagerOptions.None);
            foreach (var adapter in dm.GetCurrentAdapters())
            {
                var path = adapter.DeviceInterfacePath ?? string.Empty;
                if (path.Contains("BasicRender", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var luid = GpuMetricsCalculator.FormatLuidKey(adapter.Id.HighPart, adapter.Id.LowPart);
                var (name, vramBytes) = ReadAdapterDetailsFromRegistry(path);
                list.Add(new GpuAdapterInfo(
                    luid,
                    name ?? $"GPU {adapter.Id.LowPart:X}",
                    InferIsIntegrated(adapter, name, vramBytes),
                    vramBytes));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
        {
            return [];
        }

        return list;
    }

    public RawGpuSample? CaptureSample()
    {
        var ids = _counterIds.Value;
        if (ids is null)
        {
            return null;
        }

        try
        {
            var query = string.Create(CultureInfo.InvariantCulture, $"{ids.EngineObjectIndex} {ids.MemoryObjectIndex}");
            if (Registry.PerformanceData.GetValue(query) is byte[] bytes)
            {
                return GpuMetricsCalculator.ParsePerflibBlob(bytes, ids, _timeProvider.GetUtcNow());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or PlatformNotSupportedException)
        {
            // Return null cleanly if Perflib is unavailable in restricted environments.
        }

        return null;
    }

    private static bool InferIsIntegrated(DisplayAdapter adapter, string? name, long vramBytes)
    {
        // Discrete GPUs expose dedicated VRAM (> 512 MiB); integrated iGPUs/APUs either report small carved-out VRAM or defer rendering.
        if (vramBytes > 512L * 1024 * 1024)
        {
            return false;
        }

        if (vramBytes is > 0 and <= 512L * 1024 * 1024)
        {
            return true;
        }

        if (adapter.PreferredRenderAdapter is { } preferred && preferred.Id.LowPart != adapter.Id.LowPart)
        {
            return true;
        }

        return name is not null &&
               (name.Contains("UHD", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Radeon Graphics", StringComparison.OrdinalIgnoreCase));
    }

    private static (string? Name, long VramBytes) ReadAdapterDetailsFromRegistry(string deviceInterfacePath)
    {
        try
        {
            var trimmed = deviceInterfacePath.StartsWith(@"\??\", StringComparison.Ordinal)
                ? deviceInterfacePath[4..]
                : deviceInterfacePath;
            var parts = trimmed.Split('#');
            if (parts.Length < 3)
            {
                return (null, 0);
            }

            var enumPath = $@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}\{parts[2]}";
            using var enumKey = Registry.LocalMachine.OpenSubKey(enumPath);
            var driverRel = enumKey?.GetValue("Driver") as string;
            if (!string.IsNullOrWhiteSpace(driverRel))
            {
                using var clsKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverRel}");
                if (clsKey is not null)
                {
                    var name = clsKey.GetValue("DriverDesc") as string;
                    var rawMem = clsKey.GetValue("HardwareInformation.qwMemorySize");
                    var vram = rawMem switch
                    {
                        long l => l,
                        int i => i,
                        byte[] b when b.Length == 8 => BitConverter.ToInt64(b, 0),
                        _ => 0L
                    };
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return (name, Math.Max(0L, vram));
                    }
                }
            }

            if (enumKey?.GetValue("DeviceDesc") is string desc)
            {
                var semi = desc.IndexOf(';', StringComparison.Ordinal);
                return (semi >= 0 ? desc[(semi + 1)..] : desc, 0);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Fall back cleanly when registry metadata cannot be read.
        }

        return (null, 0);
    }

    private static GpuPerfCounterIds? ResolveCounterIds()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(_perflibKey);
            if (key?.GetValue("Counter") is not string[] pairs)
            {
                return null;
            }

            int engineObj = -1;
            int memObj = -1;
            var utilIds = new HashSet<int>();
            var dedIds = new HashSet<int>();
            var sharedIds = new HashSet<int>();

            for (var i = 0; i + 1 < pairs.Length; i += 2)
            {
                if (!int.TryParse(pairs[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                {
                    continue;
                }

                switch (pairs[i + 1])
                {
                    case "GPU Engine": engineObj = idx; break;
                    case "GPU Adapter Memory": memObj = idx; break;
                    case "Utilization Percentage": utilIds.Add(idx); break;
                    case "Dedicated Usage": dedIds.Add(idx); break;
                    case "Shared Usage": sharedIds.Add(idx); break;
                }
            }

            return engineObj > 0 && memObj > 0 && utilIds.Count > 0
                ? new GpuPerfCounterIds(engineObj, memObj, utilIds, dedIds, sharedIds)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>On-demand multi-adapter GPU utilization and VRAM monitor polling only while visible.</summary>
public sealed class GpuMonitorService : IDisposable
{
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(1);

    private readonly IGpuMetricsSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();

    private ITimer? _pollTimer;
    private IReadOnlyList<GpuAdapterInfo> _adapters = [];
    private RawGpuSample? _previousRaw;
    private GpuSnapshot _latest = GpuSnapshot.Empty;
    private int _activeViewers;
    private bool _disposed;

    /// <inheritdoc/>
    public GpuMonitorService(IGpuMetricsSource source, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Occurs when <see cref="LatestSnapshot"/> updates.</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>Gets whether background polling is active for an open flyout.</summary>
    public bool IsPolling { get { lock (_sync) { return _pollTimer is not null; } } }

    /// <summary>Gets the most recent multi-adapter GPU snapshot.</summary>
    public GpuSnapshot LatestSnapshot { get { lock (_sync) { return _latest; } } }

    /// <summary>Starts or stops 1s polling based on visible UI presence.</summary>
    public void SetViewerActive(bool isVisible, bool sampleSynchronously = true)
    {
        var shouldSample = false;
        lock (_sync)
        {
            if (_disposed) { return; }
            _activeViewers = isVisible ? _activeViewers + 1 : Math.Max(0, _activeViewers - 1);
            if (_activeViewers > 0 && _pollTimer is null)
            {
                if (sampleSynchronously && _adapters.Count == 0)
                {
                    _adapters = _source.DiscoverAdapters();
                }

                var dueTime = sampleSynchronously ? _pollInterval : TimeSpan.FromMilliseconds(1);
                _pollTimer = _timeProvider.CreateTimer(static s => ((GpuMonitorService)s!).OnTimerTick(), this, dueTime, _pollInterval);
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

    /// <summary>Captures a GPU telemetry sample immediately.</summary>
    public void SampleNow()
    {
        IReadOnlyList<GpuAdapterInfo> adapters;
        lock (_sync)
        {
            if (_disposed) { return; }
            if (_adapters.Count == 0) { _adapters = _source.DiscoverAdapters(); }
            adapters = _adapters;
        }

        var current = _source.CaptureSample();
        if (current is null) { return; }

        lock (_sync)
        {
            if (_disposed) { return; }
            _latest = GpuMetricsCalculator.ComputeSnapshot(adapters, _previousRaw, current);
            _previousRaw = current;
        }

        SnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops polling immediately when the module stops.</summary>
    public void Stop()
    {
        lock (_sync)
        {
            _activeViewers = 0;
            _pollTimer?.Dispose();
            _pollTimer = null;
            _previousRaw = null;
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
        }
    }
}
