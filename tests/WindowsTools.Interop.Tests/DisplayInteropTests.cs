using Windows.Win32.Devices.Display;
using Xunit;
using Xunit.Abstractions;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies the monitor, power-notification, and radio wrappers used by the Display module.
/// </summary>
public sealed class DisplayInteropTests(ITestOutputHelper output)
{
    /// <summary>Embedded outputs and the INTERNAL flag mean a built-in panel; cables do not.</summary>
    [Theory]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED, true)]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED, true)]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL, true)]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI, false)]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL, false)]
    [InlineData(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DVI, false)]
    internal void OutputTechnologyMapsToInternalPanel(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY technology, bool expected)
    {
        Assert.Equal(expected, DisplayMonitorInterop.IsEmbedded(technology));
    }

    /// <summary>Only suspend and the two resume codes are reported.</summary>
    [Theory]
    [InlineData(4u, PowerTransition.Suspending)]
    [InlineData(7u, PowerTransition.Resumed)]
    [InlineData(18u, PowerTransition.Resumed)]
    [InlineData(10u, null)]
    [InlineData(0x8013u, null)]
    public void PowerBroadcastCodesMapToTransitions(uint code, PowerTransition? expected)
    {
        Assert.Equal(expected, SuspendResumeNotifier.Map(code));
    }

    /// <summary>Listing monitors works on any machine, including CI without a display, and never throws.</summary>
    [Fact]
    public void GetMonitorsReturnsWellFormedEntries()
    {
        var monitors = new DisplayMonitorInterop().GetMonitors();

        foreach (var monitor in monitors)
        {
            output.WriteLine($"{monitor.GdiDeviceName} #{monitor.PhysicalIndex} '{monitor.FriendlyName}' internal={monitor.IsInternal}");
            Assert.False(string.IsNullOrEmpty(monitor.Id));
            Assert.False(string.IsNullOrEmpty(monitor.GdiDeviceName));
            Assert.True(monitor.PhysicalIndex >= 0);
        }

        Assert.Equal(monitors.Count, monitors.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>A monitor that does not exist fails gracefully instead of throwing.</summary>
    [Fact]
    public void DdcOnUnknownMonitorReturnsFalse()
    {
        var interop = new DisplayMonitorInterop();
        var missing = new DisplayMonitorDevice("missing", @"\\.\DISPLAY_DOES_NOT_EXIST", 0, string.Empty, false);

        Assert.False(interop.TryGetVcpFeature(missing, 0x10, out var current, out var maximum));
        Assert.Equal(0u, current);
        Assert.Equal(0u, maximum);
        Assert.False(interop.TrySetVcpFeature(missing, 0x10, 50));
    }

    /// <summary>Reading the built-in panel never throws; desktops simply report no panel.</summary>
    [Fact]
    public void InternalPanelReadIsSafe()
    {
        var brightness = new InternalPanelBrightnessInterop().TryGetBrightness();

        output.WriteLine($"Internal panel brightness: {brightness?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
        Assert.True(brightness is null or >= 0 and <= 100);
    }

    /// <summary>Registering for sleep notifications works without admin, and disposing twice is safe.</summary>
    [Fact]
    public void SuspendResumeSubscriptionCanBeDisposedTwice()
    {
        var registration = new SuspendResumeNotifier().Subscribe(_ => { });

        registration.Dispose();
        registration.Dispose();
    }
}
