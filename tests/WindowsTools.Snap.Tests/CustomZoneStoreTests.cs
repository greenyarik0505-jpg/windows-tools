using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Settings;
using WindowsTools.Modules.Snap;
using Xunit;

namespace WindowsTools.Snap.Tests;

/// <summary>
/// Tests for <see cref="CustomZoneStore"/> and <see cref="CustomZoneCycler"/>.
/// </summary>
public sealed class CustomZoneStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "wt-snap-zones-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Verifies: zones are saved separately per monitor configuration, survive a reload, and an empty list removes them.
    /// </summary>
    [Fact]
    public async Task ZonesArePersistedPerMonitorConfiguration()
    {
        var store = new FileSettingsStore(_tempDir, NullLogger<FileSettingsStore>.Instance);
        var zones = new CustomZoneStore(store);
        await zones.InitializeAsync();

        var left = new MonitorLayoutKey("0,0,1920,1080", 1920, 1040, 96);
        var right = new MonitorLayoutKey("1920,0,2560,1440", 2560, 1400, 144);

        await zones.SetZonesAsync(left, [new NormalizedZone("a", 0, 0, 0.5, 1)]);
        await zones.SetZonesAsync(right, [new NormalizedZone("b", 0.5, 0, 0.5, 1), new NormalizedZone("c", 0, 0.5, 1, 0.5)]);

        var reloaded = new CustomZoneStore(store);
        await reloaded.InitializeAsync();

        Assert.Single(reloaded.GetZones(left));
        Assert.Equal(2, reloaded.GetZones(right).Count);
        Assert.NotEqual(left.ToStorageKey(), right.ToStorageKey());

        await reloaded.SetZonesAsync(left, []);
        var again = new CustomZoneStore(store);
        await again.InitializeAsync();
        Assert.Empty(again.GetZones(left));
        Assert.Equal(2, again.GetZones(right).Count);
    }

    /// <summary>
    /// Verifies: cycling wraps around and reports nothing for an empty layout.
    /// </summary>
    [Fact]
    public void CyclerWrapsAround()
    {
        Assert.Equal(-1, CustomZoneCycler.Next(-1, 0));
        Assert.Equal(0, CustomZoneCycler.Next(-1, 3));
        Assert.Equal(1, CustomZoneCycler.Next(0, 3));
        Assert.Equal(2, CustomZoneCycler.Next(1, 3));
        Assert.Equal(0, CustomZoneCycler.Next(2, 3));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
