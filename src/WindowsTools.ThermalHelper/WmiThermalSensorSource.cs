using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WindowsTools.Core.Telemetry;

namespace WindowsTools.ThermalHelper;

/// <summary>Reads ACPI thermal zones, storage SMART temperatures, and fan speeds via Windows WMI.</summary>
[SupportedOSPlatform("windows")]
public sealed class WmiThermalSensorSource : ISystemThermalSource
{
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new instance of the <see cref="WmiThermalSensorSource"/> class.</summary>
    /// <param name="timeProvider">Optional clock used to stamp snapshots.</param>
    public WmiThermalSensorSource(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<SystemThermalSnapshot> ReadSnapshotAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run(() => ReadSnapshotCore(ct), ct);
    }

    private SystemThermalSnapshot ReadSnapshotCore(CancellationToken ct)
    {
        var readings = new List<ThermalSensorReading>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ReadAcpiThermalZones(readings, seenIds, ct);
        ReadPerfThermalZones(readings, seenIds, ct);
        ReadStorageTemperatures(readings, seenIds, ct);
        ReadFanRpms(readings, seenIds, ct);

        return new SystemThermalSnapshot(
            HelperAvailable: true,
            RequiresElevation: false,
            Readings: readings,
            CapturedAtUtc: _timeProvider.GetUtcNow());
    }

    private static void ReadAcpiThermalZones(
        List<ThermalSensorReading> readings,
        HashSet<string> seenIds,
        CancellationToken ct)
    {
        TryQueryWmi(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature", obj =>
        {
            ct.ThrowIfCancellationRequested();
            if (obj["CurrentTemperature"] is not (uint or int or ushort or ulong))
            {
                return;
            }

            var raw = Convert.ToUInt32(obj["CurrentTemperature"], System.Globalization.CultureInfo.InvariantCulture);
            if (!ThermalTemperatureConverter.TryKelvinTenthsToCelsius(raw, out var celsius))
            {
                return;
            }

            var instance = obj["InstanceName"] as string ?? "TZ00";
            var friendly = NormalizeZoneName(instance);
            var id = $"acpi:{instance}";
            if (seenIds.Add(id))
            {
                readings.Add(new ThermalSensorReading(id, friendly, ClassifyThermalKind(friendly), celsius, "°C"));
            }
        });
    }

    private static void ReadPerfThermalZones(
        List<ThermalSensorReading> readings,
        HashSet<string> seenIds,
        CancellationToken ct)
    {
        TryQueryWmi(@"root\CIMV2", "SELECT Name, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation", obj =>
        {
            ct.ThrowIfCancellationRequested();
            if (!ThermalTemperatureConverter.TryExtractNumericValue(obj["Temperature"], out var raw))
            {
                return;
            }
            if (!ThermalTemperatureConverter.TryKelvinOrCelsiusToCelsius(raw, out var celsius))
            {
                return;
            }

            var rawName = obj["Name"] as string ?? "Zone";
            var friendly = NormalizeZoneName(rawName);
            var id = $"perf:{rawName}";
            if (seenIds.Add(id))
            {
                readings.Add(new ThermalSensorReading(id, friendly, ClassifyThermalKind(friendly), celsius, "°C"));
            }
        });
    }

    private static void ReadStorageTemperatures(
        List<ThermalSensorReading> readings,
        HashSet<string> seenIds,
        CancellationToken ct)
    {
        TryQueryWmi(@"root\Microsoft\Windows\Storage", "SELECT ObjectId, FriendlyName FROM MSFT_PhysicalDisk", disk =>
        {
            ct.ThrowIfCancellationRequested();
            var friendly = (disk["FriendlyName"] as string)?.Trim();
            if (string.IsNullOrWhiteSpace(friendly))
            {
                friendly = "Drive";
            }

            var objectId = disk["ObjectId"] as string ?? friendly;
            foreach (ManagementBaseObject rel in ((ManagementObject)disk).GetRelated("MSFT_StorageReliabilityCounter"))
            {
                using (rel)
                {
                    if (!ThermalTemperatureConverter.TryStorageTempToCelsius(rel["Temperature"], out var celsius))
                    {
                        continue;
                    }

                    var id = $"drive:{objectId}";
                    if (seenIds.Add(id))
                    {
                        readings.Add(new ThermalSensorReading(id, friendly, ThermalSensorKind.Drive, celsius, "°C"));
                    }

                    break;
                }
            }
        });
    }

    private static void ReadFanRpms(
        List<ThermalSensorReading> readings,
        HashSet<string> seenIds,
        CancellationToken ct)
    {
        TryQueryWmi(@"root\CIMV2", "SELECT DeviceID, Name, DesiredSpeed FROM Win32_Fan", obj =>
        {
            ct.ThrowIfCancellationRequested();
            if (!ThermalTemperatureConverter.TryExtractNumericValue(obj["DesiredSpeed"], out var rpm))
            {
                return;
            }
            if (rpm <= 0 || rpm > 20000)
            {
                return;
            }

            var name = (obj["Name"] as string)?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "System Fan";
            }

            var id = $"fan:{obj["DeviceID"] as string ?? name}";
            if (seenIds.Add(id))
            {
                readings.Add(new ThermalSensorReading(id, name, ThermalSensorKind.FanRpm, Math.Round(rpm, 0), "RPM"));
            }
        });
    }

    private static void TryQueryWmi(string scopePath, string query, Action<ManagementBaseObject> onRow)
    {
        try
        {
            var scope = new ManagementScope(scopePath);
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query));
            using var results = searcher.Get();
            foreach (ManagementBaseObject row in results)
            {
                using (row)
                {
                    onRow(row);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException or PlatformNotSupportedException)
        {
            // Individual WMI namespaces vary by hardware vendor and privilege level.
        }
    }

    private static string NormalizeZoneName(string raw)
    {
        var trimmed = raw.Trim();
        var slashIndex = trimmed.LastIndexOf('\\');
        if (slashIndex >= 0 && slashIndex + 1 < trimmed.Length)
        {
            trimmed = trimmed[(slashIndex + 1)..];
        }

        return trimmed.Replace("_0", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
    }

    private static ThermalSensorKind ClassifyThermalKind(string name)
    {
        if (name.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("VGA", StringComparison.OrdinalIgnoreCase))
        {
            return ThermalSensorKind.Gpu;
        }

        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("PROC", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("PKG", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("TZS", StringComparison.OrdinalIgnoreCase))
        {
            return ThermalSensorKind.Cpu;
        }

        return ThermalSensorKind.Board;
    }
}
