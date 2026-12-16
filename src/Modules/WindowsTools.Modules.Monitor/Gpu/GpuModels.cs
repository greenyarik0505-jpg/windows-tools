using System.Globalization;
using System.Text;

namespace WindowsTools.Modules.Monitor.Gpu;

/// <summary>Discovered GPU adapter metadata.</summary>
public sealed record GpuAdapterInfo(
    string LuidKey,
    string Name,
    bool IsIntegrated,
    long TotalDedicatedBytes);

/// <summary>Raw GPU engine tick sums and adapter memory counters from Perflib.</summary>
public sealed record RawGpuSample(
    DateTimeOffset CapturedAtUtc,
    long PerfTime100Ns,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> EngineTicksByLuid,
    IReadOnlyDictionary<string, (long DedicatedUsed, long SharedUsed)> MemoryByLuid);

/// <summary>Computed GPU utilization and memory status for one adapter.</summary>
public sealed record GpuAdapterSnapshot(
    string LuidKey,
    string Name,
    bool IsIntegrated,
    double UtilizationPercent,
    long DedicatedUsedBytes,
    long DedicatedTotalBytes,
    long SharedUsedBytes);

/// <summary>Combined snapshot for all active GPU adapters.</summary>
public sealed record GpuSnapshot(
    IReadOnlyList<GpuAdapterSnapshot> Adapters,
    DateTimeOffset CapturedAtUtc)
{
    /// <summary>Empty snapshot before the first telemetry sample completes.</summary>
    public static GpuSnapshot Empty { get; } = new([], DateTimeOffset.MinValue);
}

/// <summary>Dynamic Perflib counter index table resolved from the English Windows registry table.</summary>
public sealed record GpuPerfCounterIds(
    int EngineObjectIndex,
    int MemoryObjectIndex,
    IReadOnlySet<int> UtilizationCounterIndices,
    IReadOnlySet<int> DedicatedUsageCounterIndices,
    IReadOnlySet<int> SharedUsageCounterIndices);

/// <summary>Parses Windows Perflib binary blobs and computes per-adapter GPU utilization and VRAM figures.</summary>
public static class GpuMetricsCalculator
{
    /// <summary>Builds canonical LUID key matching Windows GPU Perflib instance names.</summary>
    public static string FormatLuidKey(int highPart, uint lowPart) =>
        string.Create(CultureInfo.InvariantCulture, $"luid_0x{(uint)highPart:X8}_0x{lowPart:X8}");

    /// <summary>Computes per-adapter utilization (max across GPU engines) and VRAM usage from consecutive samples.</summary>
    public static GpuSnapshot ComputeSnapshot(
        IReadOnlyList<GpuAdapterInfo> adapters,
        RawGpuSample? previous,
        RawGpuSample current)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(current);

        var elapsed100Ns = previous is null ? 0L : current.PerfTime100Ns - previous.PerfTime100Ns;
        var results = new List<GpuAdapterSnapshot>(adapters.Count);

        foreach (var adapter in adapters)
        {
            var util = 0.0;
            if (elapsed100Ns > 0 &&
                previous is not null &&
                previous.EngineTicksByLuid.TryGetValue(adapter.LuidKey, out var prevEngines) &&
                current.EngineTicksByLuid.TryGetValue(adapter.LuidKey, out var currEngines))
            {
                foreach (var pair in currEngines)
                {
                    if (prevEngines.TryGetValue(pair.Key, out var prevTicks) && pair.Value >= prevTicks)
                    {
                        var enginePct = (pair.Value - prevTicks) * 100.0 / elapsed100Ns;
                        if (enginePct > util)
                        {
                            util = enginePct;
                        }
                    }
                }
            }

            current.MemoryByLuid.TryGetValue(adapter.LuidKey, out var mem);
            var dedicatedUsed = Math.Max(0L, mem.DedicatedUsed);
            var sharedUsed = Math.Max(0L, mem.SharedUsed);

            results.Add(new GpuAdapterSnapshot(
                adapter.LuidKey,
                adapter.Name,
                adapter.IsIntegrated,
                Math.Clamp(util, 0.0, 100.0),
                dedicatedUsed,
                Math.Max(0L, adapter.TotalDedicatedBytes),
                sharedUsed));
        }

        return new GpuSnapshot(results, current.CapturedAtUtc);
    }

    /// <summary>Parses a Windows <c>PERF_DATA_BLOCK</c> binary response for GPU engine and adapter memory objects.</summary>
    public static RawGpuSample? ParsePerflibBlob(byte[]? bytes, GpuPerfCounterIds ids, DateTimeOffset capturedAtUtc)
    {
        if (bytes is null || bytes.Length < 76 || !string.Equals(Encoding.Unicode.GetString(bytes, 0, 8), "PERF", StringComparison.Ordinal))
        {
            return null;
        }

        var headerLen = BitConverter.ToInt32(bytes, 24);
        var numObjects = BitConverter.ToInt32(bytes, 28);
        var perfTime100Ns = BitConverter.ToInt64(bytes, 68);
        if (headerLen < 72 || headerLen > bytes.Length || numObjects <= 0)
        {
            return null;
        }

        var engineTicks = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        var memoryByLuid = new Dictionary<string, (long Dedicated, long Shared)>(StringComparer.OrdinalIgnoreCase);

        var pos = headerLen;
        for (var o = 0; o < numObjects && pos + 52 <= bytes.Length; o++)
        {
            var totalByteLen = BitConverter.ToInt32(bytes, pos);
            var defLen = BitConverter.ToInt32(bytes, pos + 4);
            var hdrObjLen = BitConverter.ToInt32(bytes, pos + 8);
            var objTitleIdx = BitConverter.ToInt32(bytes, pos + 12);
            var numCounters = BitConverter.ToInt32(bytes, pos + 32);
            var numInstances = BitConverter.ToInt32(bytes, pos + 40);
            if (totalByteLen <= 0 || pos + totalByteLen > bytes.Length)
            {
                break;
            }

            var defs = ReadCounterDefs(bytes, pos + hdrObjLen, numCounters, pos + totalByteLen);
            if (numInstances > 0 && (objTitleIdx == ids.EngineObjectIndex || objTitleIdx == ids.MemoryObjectIndex))
            {
                var ipos = pos + defLen;
                for (var i = 0; i < numInstances && ipos + 24 <= pos + totalByteLen; i++)
                {
                    var iByteLen = BitConverter.ToInt32(bytes, ipos);
                    var nameOffset = BitConverter.ToInt32(bytes, ipos + 16);
                    var nameLen = BitConverter.ToInt32(bytes, ipos + 20);
                    var dataPos = ipos + iByteLen;
                    if (iByteLen <= 0 || dataPos + 4 > pos + totalByteLen)
                    {
                        break;
                    }

                    var dataLen = BitConverter.ToInt32(bytes, dataPos);
                    if (dataLen <= 0 || dataPos + dataLen > pos + totalByteLen)
                    {
                        break;
                    }

                    var instName = ReadUnicodeSafe(bytes, ipos + nameOffset, nameLen);
                    if (objTitleIdx == ids.EngineObjectIndex)
                    {
                        AccumulateEngineTicks(bytes, dataPos, defs, ids, instName, engineTicks);
                    }
                    else
                    {
                        RecordAdapterMemory(bytes, dataPos, defs, ids, instName, memoryByLuid);
                    }

                    ipos = dataPos + dataLen;
                }
            }

            pos += totalByteLen;
        }

        var readonlyEngines = engineTicks.ToDictionary(
            p => p.Key,
            p => (IReadOnlyDictionary<string, long>)p.Value,
            StringComparer.OrdinalIgnoreCase);
        return new RawGpuSample(capturedAtUtc, perfTime100Ns, readonlyEngines, memoryByLuid);
    }

    /// <summary>Formats VRAM capacity cleanly in MB or GB.</summary>
    public static string FormatVramSize(long bytes)
    {
        var safe = Math.Max(0L, bytes);
        const double OneGb = 1024.0 * 1024.0 * 1024.0;
        const double OneMb = 1024.0 * 1024.0;
        return safe >= OneGb
            ? string.Create(CultureInfo.CurrentCulture, $"{safe / OneGb:0.0} GB")
            : string.Create(CultureInfo.CurrentCulture, $"{safe / OneMb:0} MB");
    }

    private static (int Idx, int Size, int Offset)[] ReadCounterDefs(byte[] bytes, int start, int count, int limit)
    {
        var list = new List<(int, int, int)>(Math.Max(0, count));
        var cpos = start;
        for (var c = 0; c < count && cpos + 40 <= limit; c++)
        {
            var len = BitConverter.ToInt32(bytes, cpos);
            if (len <= 0 || cpos + len > limit) { break; }
            list.Add((BitConverter.ToInt32(bytes, cpos + 4), BitConverter.ToInt32(bytes, cpos + 32), BitConverter.ToInt32(bytes, cpos + 36)));
            cpos += len;
        }

        return [.. list];
    }

    private static void AccumulateEngineTicks(
        byte[] bytes,
        int dataPos,
        (int Idx, int Size, int Offset)[] defs,
        GpuPerfCounterIds ids,
        string instName,
        Dictionary<string, Dictionary<string, long>> target)
    {
        var luid = ExtractLuidToken(instName);
        if (luid is null) { return; }

        var engIdx = instName.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
        var engineKey = engIdx >= 0 ? instName[(engIdx + 1)..] : "eng_0";

        foreach (var d in defs)
        {
            if (!ids.UtilizationCounterIndices.Contains(d.Idx)) { continue; }
            var ticks = ReadCounterValue(bytes, dataPos, d.Size, d.Offset);
            if (!target.TryGetValue(luid, out var map))
            {
                map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                target[luid] = map;
            }

            map[engineKey] = map.TryGetValue(engineKey, out var curr) ? curr + ticks : ticks;
        }
    }

    private static void RecordAdapterMemory(
        byte[] bytes,
        int dataPos,
        (int Idx, int Size, int Offset)[] defs,
        GpuPerfCounterIds ids,
        string instName,
        Dictionary<string, (long Dedicated, long Shared)> target)
    {
        var luid = ExtractLuidToken(instName);
        if (luid is null) { return; }

        long dedicated = 0;
        long shared = 0;
        foreach (var d in defs)
        {
            if (ids.DedicatedUsageCounterIndices.Contains(d.Idx)) { dedicated = ReadCounterValue(bytes, dataPos, d.Size, d.Offset); }
            else if (ids.SharedUsageCounterIndices.Contains(d.Idx)) { shared = ReadCounterValue(bytes, dataPos, d.Size, d.Offset); }
        }

        target[luid] = (dedicated, shared);
    }

    private static long ReadCounterValue(byte[] bytes, int dataPos, int size, int offset) =>
        offset >= 0 && dataPos + offset + size <= bytes.Length
            ? (size == 8 ? BitConverter.ToInt64(bytes, dataPos + offset) : BitConverter.ToInt32(bytes, dataPos + offset))
            : 0L;

    private static string? ExtractLuidToken(string instName)
    {
        var idx = instName.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) { return null; }
        var end = instName.IndexOf("_phys_", idx, StringComparison.OrdinalIgnoreCase);
        return end > idx ? instName[idx..end] : instName[idx..];
    }

    private static string ReadUnicodeSafe(byte[] bytes, int offset, int byteLen)
    {
        if (offset < 0 || byteLen <= 2 || offset + byteLen > bytes.Length) { return string.Empty; }
        return Encoding.Unicode.GetString(bytes, offset, byteLen - 2).TrimEnd('\0');
    }
}
