using System.IO.Pipes;
using System.Text.Json;
using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>Tests ITrayHost badge state propagation and NamedPipeThermalSource fallback/IPC parsing.</summary>
public sealed class TrayBadgeAndThermalTests
{
    /// <summary>Verifies TrayHost tracks per-module badge text, fires BadgeChanged on real changes, and clears cleanly.</summary>
    [Fact]
    public void TrayHostManagesPerModuleBadgesCleanly()
    {
        var host = new TrayHost();
        var events = 0;
        host.BadgeChanged += (_, _) => events++;

        host.SetBadgeText("monitor", "42%");
        Assert.Equal("42%", host.BadgeText);
        Assert.Equal(1, events);

        host.SetBadgeText("monitor", "42%");
        Assert.Equal(1, events);

        host.SetBadgeText("monitor", null);
        Assert.Null(host.BadgeText);
        Assert.Equal(2, events);
    }

    /// <summary>Verifies NamedPipeThermalSource degrades cleanly when absent and deserializes pipe snapshots when present.</summary>
    [Fact]
    public async Task NamedPipeThermalSourceHandlesMissingAndConnectedHelperCleanly()
    {
        var pipeName = $"WindowsTools.Thermal.Test.{Guid.NewGuid():N}";
        var client = new NamedPipeThermalSource(pipeName);

        var unavailable = await client.ReadSnapshotAsync();
        Assert.False(unavailable.HelperAvailable);
        Assert.True(unavailable.RequiresElevation);

        var expected = new SystemThermalSnapshot(
            HelperAvailable: true,
            RequiresElevation: false,
            [new ThermalSensorReading("cpu.pkg", "CPU Package", ThermalSensorKind.Cpu, 61.5, "°C")],
            DateTimeOffset.UtcNow);

        var serveTask = Task.Run(async () =>
        {
            await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await server.WaitForConnectionAsync();
            await JsonSerializer.SerializeAsync(server, expected);
            await server.FlushAsync();
        });

        var result = await client.ReadSnapshotAsync();
        await serveTask;

        Assert.True(result.HelperAvailable);
        var reading = Assert.Single(result.Readings);
        Assert.Equal("CPU Package", reading.Name);
        Assert.Equal(61.5, reading.Value);
    }
}
