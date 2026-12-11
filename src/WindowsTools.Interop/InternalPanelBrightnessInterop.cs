using System.Management;

namespace WindowsTools.Interop;

/// <summary>
/// Reads and sets the brightness of the built-in laptop or tablet panel.
/// </summary>
/// <remarks>WMI calls are slow and blocking; callers must not invoke them on the UI thread.</remarks>
public interface IInternalPanelBrightnessInterop
{
    /// <summary>
    /// Gets the current brightness of the built-in panel in percent, or <c>null</c> when there is no such panel
    /// or the driver does not expose brightness through WMI.
    /// </summary>
    int? TryGetBrightness();

    /// <summary>
    /// Sets the brightness of the built-in panel.
    /// </summary>
    /// <param name="percent">Brightness from 0 to 100.</param>
    /// <returns><c>true</c> if the driver accepted the value.</returns>
    bool TrySetBrightness(int percent);
}

/// <summary>
/// WMI-backed implementation of <see cref="IInternalPanelBrightnessInterop"/> (<c>root\WMI</c>,
/// <c>WmiMonitorBrightness</c> and <c>WmiMonitorBrightnessMethods.WmiSetBrightness</c>).
/// </summary>
public sealed class InternalPanelBrightnessInterop : IInternalPanelBrightnessInterop
{
    private const string _scope = @"root\WMI";

    /// <inheritdoc />
    public int? TryGetBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                _scope,
                "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    return Convert.ToInt32(item["CurrentBrightness"], System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
        catch (ManagementException)
        {
            // "Not supported" is the normal answer on desktops and external-only setups.
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The WMI service can be unavailable (for example while the system is shutting down).
        }

        return null;
    }

    /// <inheritdoc />
    public bool TrySetBrightness(int percent)
    {
        var value = (byte)Math.Clamp(percent, 0, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                _scope,
                "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    if (item is ManagementObject instance)
                    {
                        // Timeout 0: apply immediately and keep the value.
                        instance.InvokeMethod("WmiSetBrightness", [0u, value]);
                        return true;
                    }
                }
            }
        }
        catch (ManagementException)
        {
            // No WMI brightness support on this machine.
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The WMI service can be unavailable.
        }

        return false;
    }
}
