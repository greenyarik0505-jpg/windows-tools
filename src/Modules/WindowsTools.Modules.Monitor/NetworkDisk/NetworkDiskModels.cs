using System.Globalization;

namespace WindowsTools.Modules.Monitor.NetworkDisk;

/// <summary>Raw cumulative network counter snapshot for a single active network interface.</summary>
public sealed record NetworkAdapterSample(string Id, string Name, long BytesReceived, long BytesSent);

/// <summary>Raw disk volume capacity snapshot.</summary>
public sealed record DiskVolumeSample(
    string RootPath,
    string Label,
    DriveType DriveType,
    long AvailableFreeBytes,
    long TotalBytes);

/// <summary>Point-in-time raw telemetry sample for active network adapters and mounted drives.</summary>
public sealed record RawNetworkDiskSample(
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<NetworkAdapterSample> Adapters,
    IReadOnlyList<DiskVolumeSample> Drives);

/// <summary>Display metadata for a selectable network adapter.</summary>
public sealed record NetworkAdapterOption(string Id, string Name);

/// <summary>Computed storage capacity status for a single mounted drive.</summary>
public sealed record DiskVolumeSnapshot(
    string RootPath,
    string Label,
    DriveType DriveType,
    long FreeBytes,
    long TotalBytes,
    double UsedPercent);

/// <summary>Computed live network throughput and storage status.</summary>
public sealed record NetworkDiskSnapshot(
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    IReadOnlyList<NetworkAdapterOption> Adapters,
    string? SelectedAdapterId,
    IReadOnlyList<DiskVolumeSnapshot> Drives,
    DateTimeOffset CapturedAtUtc)
{
    /// <summary>Empty snapshot before the first sample arrives.</summary>
    public static NetworkDiskSnapshot Empty { get; } =
        new(0, 0, [], null, [], DateTimeOffset.MinValue);
}

/// <summary>Pure calculations transforming raw network byte deltas and drive sizes into display snapshots.</summary>
public static class NetworkDiskCalculator
{
    /// <summary>Computes throughput for the selected adapter (or all adapters) and volume usage percentages.</summary>
    public static NetworkDiskSnapshot ComputeSnapshot(
        RawNetworkDiskSample? previous,
        RawNetworkDiskSample current,
        string? selectedAdapterId)
    {
        ArgumentNullException.ThrowIfNull(current);

        var (downRate, upRate) = ComputeRates(previous, current, selectedAdapterId);
        var adapters = current.Adapters
            .Select(a => new NetworkAdapterOption(a.Id, a.Name))
            .ToArray();

        var effectiveSelection = !string.IsNullOrEmpty(selectedAdapterId) &&
            adapters.Any(a => string.Equals(a.Id, selectedAdapterId, StringComparison.Ordinal))
            ? selectedAdapterId
            : null;

        var drives = new List<DiskVolumeSnapshot>(current.Drives.Count);
        foreach (var d in current.Drives)
        {
            var total = Math.Max(0L, d.TotalBytes);
            var free = Math.Clamp(d.AvailableFreeBytes, 0L, total);
            var usedPct = total > 0 ? Math.Clamp((total - free) * 100.0 / total, 0.0, 100.0) : 0.0;
            drives.Add(new DiskVolumeSnapshot(d.RootPath, d.Label, d.DriveType, free, total, usedPct));
        }

        return new NetworkDiskSnapshot(downRate, upRate, adapters, effectiveSelection, drives, current.CapturedAtUtc);
    }

    /// <summary>Formats bytes/second throughput cleanly using invariant units.</summary>
    public static string FormatThroughput(double bytesPerSec)
    {
        var safe = Math.Max(0.0, bytesPerSec);
        if (safe < 1024.0)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{safe:0} B/s");
        }

        var kb = safe / 1024.0;
        if (kb < 1024.0)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{kb:0.#} KB/s");
        }

        return string.Create(CultureInfo.CurrentCulture, $"{kb / 1024.0:0.##} MB/s");
    }

    /// <summary>Formats storage capacity cleanly in GB or TB.</summary>
    public static string FormatStorageSize(long bytes)
    {
        var safe = Math.Max(0L, bytes);
        const double OneTb = 1024.0 * 1024.0 * 1024.0 * 1024.0;
        const double OneGb = 1024.0 * 1024.0 * 1024.0;
        const double OneMb = 1024.0 * 1024.0;

        if (safe >= OneTb)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{safe / OneTb:0.##} TB");
        }

        if (safe >= OneGb)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{safe / OneGb:0.#} GB");
        }

        return string.Create(CultureInfo.CurrentCulture, $"{safe / OneMb:0} MB");
    }

    private static (double Down, double Up) ComputeRates(
        RawNetworkDiskSample? previous,
        RawNetworkDiskSample current,
        string? selectedAdapterId)
    {
        if (previous is null)
        {
            return (0, 0);
        }

        var elapsedSeconds = (current.CapturedAtUtc - previous.CapturedAtUtc).TotalSeconds;
        if (elapsedSeconds <= 0)
        {
            return (0, 0);
        }

        var prevById = previous.Adapters.ToDictionary(a => a.Id, StringComparer.Ordinal);
        long downDelta = 0;
        long upDelta = 0;

        foreach (var curr in current.Adapters)
        {
            if (!string.IsNullOrEmpty(selectedAdapterId) &&
                !string.Equals(curr.Id, selectedAdapterId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!prevById.TryGetValue(curr.Id, out var prev))
            {
                continue;
            }

            if (curr.BytesReceived >= prev.BytesReceived)
            {
                downDelta += curr.BytesReceived - prev.BytesReceived;
            }

            if (curr.BytesSent >= prev.BytesSent)
            {
                upDelta += curr.BytesSent - prev.BytesSent;
            }
        }

        return (downDelta / elapsedSeconds, upDelta / elapsedSeconds);
    }
}
