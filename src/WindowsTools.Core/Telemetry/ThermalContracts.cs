using System.IO.Pipes;
using System.Text.Json;

namespace WindowsTools.Core.Telemetry;

/// <summary>Hardware sensor categories reported by the elevated telemetry helper.</summary>
public enum ThermalSensorKind
{
    /// <summary>Processor package or core temperature.</summary>
    Cpu = 0,
    /// <summary>Graphics adapter core or hotspot temperature.</summary>
    Gpu = 1,
    /// <summary>NVMe/SATA drive temperature.</summary>
    Drive = 2,
    /// <summary>Motherboard or VRM thermal sensor.</summary>
    Board = 3,
    /// <summary>Cooling fan rotational speed in RPM.</summary>
    FanRpm = 4
}

/// <summary>Single hardware thermal or fan reading.</summary>
/// <param name="Id">Stable sensor identifier.</param>
/// <param name="Name">Human-readable hardware sensor name.</param>
/// <param name="Kind">Sensor category.</param>
/// <param name="Value">Numeric value in °C or RPM.</param>
/// <param name="Unit">Display unit string (°C or RPM).</param>
public sealed record ThermalSensorReading(
    string Id,
    string Name,
    ThermalSensorKind Kind,
    double Value,
    string Unit);

/// <summary>Snapshot returned by <see cref="ISystemThermalSource"/>.</summary>
/// <param name="HelperAvailable">Whether an elevated telemetry helper responded cleanly.</param>
/// <param name="RequiresElevation">Whether elevated privileges are needed to read hardware sensors.</param>
/// <param name="Readings">Available sensor readings.</param>
/// <param name="CapturedAtUtc">UTC timestamp when snapshot was captured.</param>
public sealed record SystemThermalSnapshot(
    bool HelperAvailable,
    bool RequiresElevation,
    IReadOnlyList<ThermalSensorReading> Readings,
    DateTimeOffset CapturedAtUtc)
{
    /// <summary>Default snapshot returned when no elevated sensor helper is running.</summary>
    public static SystemThermalSnapshot Unavailable { get; } = new(false, true, [], DateTimeOffset.MinValue);
}

/// <summary>Core contract allowing Monitor to read hardware temperatures cleanly without elevation in the main UI process.</summary>
public interface ISystemThermalSource
{
    /// <summary>Reads current hardware sensor readings from the privileged helper pipe when available.</summary>
    Task<SystemThermalSnapshot> ReadSnapshotAsync(CancellationToken ct = default);
}

/// <summary>Connects to the local elevated WindowsTools telemetry helper over a user-scoped named pipe.</summary>
public sealed class NamedPipeThermalSource : ISystemThermalSource
{
    /// <summary>Named pipe identifier shared between the app and elevated helper.</summary>
    public const string DefaultPipeName = "WindowsTools.ThermalHelper";

    private readonly string _pipeName;

    /// <summary>Initializes a new instance of the <see cref="NamedPipeThermalSource"/> class.</summary>
    /// <param name="pipeName">Optional override pipe name for testing.</param>
    public NamedPipeThermalSource(string pipeName = DefaultPipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
    }

    /// <inheritdoc />
    public async Task<SystemThermalSnapshot> ReadSnapshotAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromMilliseconds(250));
            await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);

            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(2));
            var snapshot = await JsonSerializer.DeserializeAsync<SystemThermalSnapshot>(pipe, cancellationToken: readCts.Token).ConfigureAwait(false);
            return snapshot ?? SystemThermalSnapshot.Unavailable;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return SystemThermalSnapshot.Unavailable;
        }
    }
}
