using WindowsTools.Modules.Display.Brightness;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class MonitorBrightnessServiceTests
{
    [Theory]
    [InlineData(0u, 100u, 0)]
    [InlineData(44u, 100u, 44)]
    [InlineData(50u, 255u, 20)]
    [InlineData(255u, 255u, 100)]
    [InlineData(300u, 255u, 100)]
    [InlineData(10u, 0u, 0)]
    public void ToPercentScalesAndClamps(uint raw, uint maximum, int expected)
    {
        Assert.Equal(expected, MonitorBrightnessService.ToPercent(raw, maximum));
    }

    [Theory]
    [InlineData(0, 100u, 0u)]
    [InlineData(44, 100u, 44u)]
    [InlineData(50, 255u, 128u)]
    [InlineData(150, 255u, 255u)]
    [InlineData(-5, 255u, 0u)]
    public void FromPercentScalesAndClamps(int percent, uint maximum, uint expected)
    {
        Assert.Equal(expected, MonitorBrightnessService.FromPercent(percent, maximum));
    }

    [Fact]
    public async Task MonitorsAreClassifiedByHowTheyCanBeControlledAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.Internal());
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        monitors.Devices.Add(FakeMonitors.External("no-ddc"));
        monitors.Features[("ddc", 0x10)] = (128, 255);
        monitors.Features[("ddc", 0xD6)] = (1, 5);
        using var service = new MonitorBrightnessService(monitors, new FakePanel { Brightness = 70 });

        var states = await service.GetMonitorsAsync();

        Assert.Equal(3, states.Count);
        Assert.Equal(BrightnessControl.InternalPanel, states[0].Control);
        Assert.Equal(70, states[0].BrightnessPercent);
        Assert.False(states[0].SupportsPower);

        Assert.Equal(BrightnessControl.Ddc, states[1].Control);
        Assert.Equal(50, states[1].BrightnessPercent);
        Assert.True(states[1].SupportsPower);
        Assert.True(states[1].IsPoweredOn);

        Assert.Equal(BrightnessControl.Unsupported, states[2].Control);
        Assert.Null(states[2].BrightnessPercent);
        Assert.False(states[2].IsControllable);
        Assert.False(states[2].SupportsPower);
    }

    [Fact]
    public async Task InternalPanelWithoutWmiIsUnsupportedAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.Internal());
        using var service = new MonitorBrightnessService(monitors, new FakePanel { Brightness = null });

        var state = Assert.Single(await service.GetMonitorsAsync());

        Assert.Equal(BrightnessControl.Unsupported, state.Control);
        Assert.Empty(monitors.Writes);
    }

    [Fact]
    public async Task MonitorReportingZeroMaximumIsUnsupportedAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.External("broken"));
        monitors.Features[("broken", 0x10)] = (0, 0);
        using var service = new MonitorBrightnessService(monitors, new FakePanel());

        var state = Assert.Single(await service.GetMonitorsAsync());

        Assert.Equal(BrightnessControl.Unsupported, state.Control);
    }

    [Fact]
    public async Task SetBrightnessUsesTheRightBackEndAndScaleAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.Internal());
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        monitors.Features[("ddc", 0x10)] = (0, 255);
        var panel = new FakePanel { Brightness = 30 };
        using var service = new MonitorBrightnessService(monitors, panel);
        var states = await service.GetMonitorsAsync();

        Assert.True(await service.SetBrightnessAsync(states[0], 80));
        Assert.True(await service.SetBrightnessAsync(states[1], 50));

        Assert.Equal([80], panel.Writes);
        Assert.Equal([("ddc", (byte)0x10, 128u)], monitors.Writes);
    }

    [Fact]
    public async Task UnsupportedMonitorRejectsChangesWithoutCallingHardwareAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.External("no-ddc"));
        using var service = new MonitorBrightnessService(monitors, new FakePanel());
        var state = Assert.Single(await service.GetMonitorsAsync());

        Assert.False(await service.SetBrightnessAsync(state, 50));
        Assert.False(await service.SetPowerAsync(state, false));
        Assert.Empty(monitors.Writes);
    }

    [Fact]
    public async Task PowerUsesDpmOffAndOnCodesAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        monitors.Features[("ddc", 0x10)] = (50, 100);
        monitors.Features[("ddc", 0xD6)] = (1, 5);
        using var service = new MonitorBrightnessService(monitors, new FakePanel());
        var state = Assert.Single(await service.GetMonitorsAsync());

        Assert.True(await service.SetPowerAsync(state, false));
        Assert.True(await service.SetPowerAsync(state, true));

        Assert.Equal([("ddc", (byte)0xD6, 4u), ("ddc", (byte)0xD6, 1u)], monitors.Writes);
    }

    [Fact]
    public async Task MonitorInStandbyIsReportedAsOffAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        monitors.Features[("ddc", 0x10)] = (50, 100);
        monitors.Features[("ddc", 0xD6)] = (4, 5);
        using var service = new MonitorBrightnessService(monitors, new FakePanel());

        var state = Assert.Single(await service.GetMonitorsAsync());

        Assert.False(state.IsPoweredOn);
    }

    [Fact]
    public async Task StepAllChangesOnlyControllableMonitorsAndClampsAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.Internal());
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        monitors.Devices.Add(FakeMonitors.External("no-ddc"));
        monitors.Features[("ddc", 0x10)] = (95, 100);
        var panel = new FakePanel { Brightness = 40 };
        using var service = new MonitorBrightnessService(monitors, panel);

        var changed = await service.StepAllAsync(10);

        Assert.Equal(2, changed);
        Assert.Equal([50], panel.Writes);
        Assert.Equal([("ddc", (byte)0x10, 100u)], monitors.Writes);
    }

    [Fact]
    public async Task CancelledReadThrowsAsync()
    {
        var monitors = new FakeMonitors();
        monitors.Devices.Add(FakeMonitors.External("ddc"));
        using var service = new MonitorBrightnessService(monitors, new FakePanel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetMonitorsAsync(new CancellationToken(canceled: true)));
    }
}
