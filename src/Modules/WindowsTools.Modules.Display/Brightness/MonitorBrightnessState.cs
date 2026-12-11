using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Brightness;

/// <summary>
/// How the brightness of a monitor can be controlled.
/// </summary>
public enum BrightnessControl
{
    /// <summary>The monitor does not answer DDC/CI and is not a WMI-controlled built-in panel.</summary>
    Unsupported,

    /// <summary>Built-in panel controlled through WMI.</summary>
    InternalPanel,

    /// <summary>External monitor controlled through DDC/CI.</summary>
    Ddc,
}

/// <summary>
/// A snapshot of one monitor as shown in the flyout.
/// </summary>
/// <param name="Device">The monitor as reported by Windows.</param>
/// <param name="Control">How brightness is controlled, or <see cref="BrightnessControl.Unsupported"/>.</param>
/// <param name="BrightnessPercent">Current brightness from 0 to 100, or <c>null</c> when unsupported.</param>
/// <param name="RawMaximum">Maximum raw DDC/CI brightness value; 100 for the built-in panel.</param>
/// <param name="SupportsPower">Whether the monitor accepts the DDC/CI power mode command (VCP <c>0xD6</c>).</param>
/// <param name="IsPoweredOn">Whether the monitor reported itself as on.</param>
public sealed record MonitorBrightnessState(
    DisplayMonitorDevice Device,
    BrightnessControl Control,
    int? BrightnessPercent,
    uint RawMaximum,
    bool SupportsPower,
    bool IsPoweredOn)
{
    /// <summary>
    /// Gets whether the brightness of this monitor can be changed.
    /// </summary>
    public bool IsControllable => Control != BrightnessControl.Unsupported;
}
