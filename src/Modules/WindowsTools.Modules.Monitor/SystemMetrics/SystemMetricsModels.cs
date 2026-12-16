using System.Globalization;

namespace WindowsTools.Modules.Monitor.SystemMetrics;

/// <summary>Cumulative system CPU kernel, user, and idle execution times.</summary>
public readonly record struct CpuTimesSample(TimeSpan KernelTime, TimeSpan UserTime, TimeSpan IdleTime);

/// <summary>Point-in-time CPU time and working set memory sample for a running process.</summary>
public sealed record ProcessMetricsSample(uint ProcessId, string Name, TimeSpan CpuTime, long WorkingSetBytes);

/// <summary>Raw telemetry snapshot captured from Windows diagnostic APIs.</summary>
public sealed record RawSystemMetricsSample(
    DateTimeOffset CapturedAtUtc,
    CpuTimesSample Cpu,
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    IReadOnlyList<ProcessMetricsSample> Processes);

/// <summary>Computed display entry for an active process.</summary>
public sealed record TopProcessEntry(uint ProcessId, string Name, double CpuPercent, long WorkingSetBytes);

/// <summary>Computed CPU utilization, physical memory utilization, and top active processes.</summary>
public sealed record SystemMetricsSnapshot(
    double CpuUsagePercent,
    int LogicalProcessors,
    long UsedMemoryBytes,
    long TotalMemoryBytes,
    double MemoryUsagePercent,
    IReadOnlyList<TopProcessEntry> TopProcesses,
    DateTimeOffset CapturedAtUtc)
{
    /// <summary>Empty fallback snapshot before the first sample arrives.</summary>
    public static SystemMetricsSnapshot Empty { get; } =
        new(0, Environment.ProcessorCount, 0, 0, 0, [], DateTimeOffset.MinValue);
}

/// <summary>Pure calculation helpers transforming raw diagnostic deltas into Task-Manager-aligned percentages.</summary>
public static class SystemMetricsCalculator
{
    /// <summary>Computes a <see cref="SystemMetricsSnapshot"/> from consecutive raw telemetry samples.</summary>
    public static SystemMetricsSnapshot ComputeSnapshot(
        RawSystemMetricsSample? previous,
        RawSystemMetricsSample current,
        int logicalProcessors,
        int maxTopProcesses = 4)
    {
        ArgumentNullException.ThrowIfNull(current);
        var cores = Math.Max(1, logicalProcessors);
        var cpuPercent = ComputeCpuPercent(previous, current);

        var totalBytes = Math.Max(0L, current.TotalPhysicalBytes);
        var availableBytes = Math.Clamp(current.AvailablePhysicalBytes, 0L, totalBytes);
        var usedBytes = totalBytes - availableBytes;
        var memPercent = totalBytes > 0 ? Math.Clamp(usedBytes * 100.0 / totalBytes, 0.0, 100.0) : 0.0;

        var topProcesses = ComputeTopProcesses(previous, current, cores, maxTopProcesses);

        return new SystemMetricsSnapshot(
            cpuPercent,
            cores,
            usedBytes,
            totalBytes,
            memPercent,
            topProcesses,
            current.CapturedAtUtc);
    }

    /// <summary>Formats memory byte count cleanly in MB or GB for display.</summary>
    public static string FormatMemorySize(long bytes)
    {
        var safe = Math.Max(0L, bytes);
        const double OneGigabyte = 1024.0 * 1024.0 * 1024.0;
        const double OneMegabyte = 1024.0 * 1024.0;

        return safe >= OneGigabyte
            ? string.Create(CultureInfo.CurrentCulture, $"{safe / OneGigabyte:0.0} GB")
            : string.Create(CultureInfo.CurrentCulture, $"{safe / OneMegabyte:0} MB");
    }

    private static double ComputeCpuPercent(RawSystemMetricsSample? previous, RawSystemMetricsSample current)
    {
        if (previous is null)
        {
            return 0.0;
        }

        // Windows KernelTime includes IdleTime; subtracting IdleTime gives active kernel CPU ticks.
        var kernelDelta = (current.Cpu.KernelTime - previous.Cpu.KernelTime).Ticks;
        var userDelta = (current.Cpu.UserTime - previous.Cpu.UserTime).Ticks;
        var idleDelta = (current.Cpu.IdleTime - previous.Cpu.IdleTime).Ticks;
        var totalTicks = kernelDelta + userDelta;
        if (totalTicks <= 0)
        {
            return 0.0;
        }

        var activeTicks = Math.Max(0L, kernelDelta - idleDelta) + Math.Max(0L, userDelta);
        return Math.Clamp(activeTicks * 100.0 / totalTicks, 0.0, 100.0);
    }

    private static TopProcessEntry[] ComputeTopProcesses(
        RawSystemMetricsSample? previous,
        RawSystemMetricsSample current,
        int cores,
        int maxTopProcesses)
    {
        if (current.Processes.Count == 0 || maxTopProcesses <= 0)
        {
            return [];
        }

        var wallTicks = previous is null ? 0L : (current.CapturedAtUtc - previous.CapturedAtUtc).Ticks;
        Dictionary<uint, TimeSpan>? previousCpu = null;
        if (previous is not null && wallTicks > 0)
        {
            previousCpu = new Dictionary<uint, TimeSpan>(previous.Processes.Count);
            foreach (var p in previous.Processes)
            {
                previousCpu[p.ProcessId] = p.CpuTime;
            }
        }

        var list = new List<TopProcessEntry>(current.Processes.Count);
        foreach (var proc in current.Processes)
        {
            if (proc.ProcessId == 0)
            {
                continue;
            }

            var cpuPercent = 0.0;
            if (previousCpu is not null && previousCpu.TryGetValue(proc.ProcessId, out var prevTime))
            {
                var deltaTicks = (proc.CpuTime - prevTime).Ticks;
                if (deltaTicks > 0)
                {
                    cpuPercent = Math.Clamp(deltaTicks * 100.0 / (wallTicks * (double)cores), 0.0, 100.0);
                }
            }

            list.Add(new TopProcessEntry(proc.ProcessId, proc.Name, cpuPercent, Math.Max(0L, proc.WorkingSetBytes)));
        }

        return [.. list
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.WorkingSetBytes)
            .Take(maxTopProcesses)];
    }
}
