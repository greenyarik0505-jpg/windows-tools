using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace WindowsTools.Interop;

/// <summary>
/// One active display target (a physical monitor) as Windows reports it.
/// </summary>
/// <param name="Id">Stable identifier: the monitor device path, or the GDI name plus index when the path is unknown.</param>
/// <param name="GdiDeviceName">GDI source name such as <c>\\.\DISPLAY1</c>; used to find the monitor for DDC/CI.</param>
/// <param name="PhysicalIndex">Index of this monitor among the physical monitors that share the same GDI source (clone mode).</param>
/// <param name="FriendlyName">Name from the monitor EDID, or empty when the monitor does not report one.</param>
/// <param name="IsInternal">Whether the monitor is a built-in (embedded) laptop or tablet panel.</param>
public sealed record DisplayMonitorDevice(
    string Id,
    string GdiDeviceName,
    int PhysicalIndex,
    string FriendlyName,
    bool IsInternal);

/// <summary>
/// Lists connected monitors and talks to them over DDC/CI (MCCS VCP codes).
/// </summary>
/// <remarks>
/// DDC/CI goes over the monitor cable and is slow (tens of milliseconds per call, sometimes more), so callers must
/// not invoke these members on the UI thread.
/// </remarks>
public interface IDisplayMonitorInterop
{
    /// <summary>
    /// Gets the active monitors in the current display configuration.
    /// </summary>
    IReadOnlyList<DisplayMonitorDevice> GetMonitors();

    /// <summary>
    /// Reads a VCP feature from a monitor over DDC/CI.
    /// </summary>
    /// <param name="monitor">Target monitor.</param>
    /// <param name="code">VCP code, for example <c>0x10</c> for brightness.</param>
    /// <param name="current">Current value reported by the monitor.</param>
    /// <param name="maximum">Maximum value reported by the monitor.</param>
    /// <returns><c>true</c> if the monitor answered; <c>false</c> if it does not support DDC/CI or the code.</returns>
    bool TryGetVcpFeature(DisplayMonitorDevice monitor, byte code, out uint current, out uint maximum);

    /// <summary>
    /// Writes a VCP feature to a monitor over DDC/CI.
    /// </summary>
    /// <param name="monitor">Target monitor.</param>
    /// <param name="code">VCP code, for example <c>0x10</c> for brightness or <c>0xD6</c> for power mode.</param>
    /// <param name="value">New value.</param>
    /// <returns><c>true</c> if the write was accepted.</returns>
    bool TrySetVcpFeature(DisplayMonitorDevice monitor, byte code, uint value);
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IDisplayMonitorInterop"/> using the CCD API and dxva2 monitor configuration.
/// </summary>
public sealed class DisplayMonitorInterop : IDisplayMonitorInterop
{
    /// <inheritdoc />
    public IReadOnlyList<DisplayMonitorDevice> GetMonitors()
    {
        var paths = QueryActivePaths();
        var result = new List<DisplayMonitorDevice>(paths.Length);
        var indexPerSource = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            var gdiName = GetSourceGdiName(path.sourceInfo);
            if (string.IsNullOrEmpty(gdiName))
            {
                continue;
            }

            var (friendlyName, devicePath, technology) = GetTargetName(path.targetInfo);
            technology = technology == 0 ? path.targetInfo.outputTechnology : technology;

            indexPerSource.TryGetValue(gdiName, out var physicalIndex);
            indexPerSource[gdiName] = physicalIndex + 1;

            var id = string.IsNullOrEmpty(devicePath) ? $"{gdiName}#{physicalIndex}" : devicePath;
            result.Add(new DisplayMonitorDevice(id, gdiName, physicalIndex, friendlyName, IsEmbedded(technology)));
        }

        return result;
    }

    /// <inheritdoc />
    public bool TryGetVcpFeature(DisplayMonitorDevice monitor, byte code, out uint current, out uint maximum)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        uint readCurrent = 0;
        uint readMaximum = 0;
        var ok = WithPhysicalMonitor(monitor, handle =>
        {
            unsafe
            {
                uint cur;
                uint max;
                MC_VCP_CODE_TYPE type;
                var success = PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, code, &type, &cur, &max) != 0;
                readCurrent = cur;
                readMaximum = max;
                return success;
            }
        });

        current = ok ? readCurrent : 0;
        maximum = ok ? readMaximum : 0;
        return ok;
    }

    /// <inheritdoc />
    public bool TrySetVcpFeature(DisplayMonitorDevice monitor, byte code, uint value)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return WithPhysicalMonitor(monitor, handle => PInvoke.SetVCPFeature(handle, code, value) != 0);
    }

    /// <summary>
    /// Returns whether a CCD output technology value means a built-in panel.
    /// </summary>
    /// <remarks>Microsoft documents that the embedded values win over <c>INTERNAL</c>, which is checked as a flag.</remarks>
    internal static bool IsEmbedded(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY technology) =>
        technology is DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
            or DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED
        || (unchecked((uint)technology) & unchecked((uint)DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL)) != 0;

    internal static DISPLAYCONFIG_PATH_INFO[] QueryActivePaths()
    {
        // The configuration can change between the two calls; retry a few times as the docs recommend.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (PInvoke.GetDisplayConfigBufferSizes(
                    QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS,
                    out var pathCount,
                    out var modeCount) != WIN32_ERROR.ERROR_SUCCESS)
            {
                return [];
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            var error = PInvoke.QueryDisplayConfig(
                QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS,
                ref pathCount,
                paths,
                ref modeCount,
                modes);

            if (error == WIN32_ERROR.ERROR_SUCCESS)
            {
                return paths.AsSpan(0, (int)pathCount).ToArray();
            }

            if (error != WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
            {
                return [];
            }
        }

        return [];
    }

    private static string GetSourceGdiName(DISPLAYCONFIG_PATH_SOURCE_INFO source)
    {
        var request = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = source.adapterId,
                id = source.id,
            },
        };

        return PInvoke.DisplayConfigGetDeviceInfo(ref request.header) == 0
            ? request.viewGdiDeviceName.ToString()
            : string.Empty;
    }

    internal static (string FriendlyName, string DevicePath, DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY Technology) GetTargetName(
        DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var request = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                adapterId = target.adapterId,
                id = target.id,
            },
        };

        return PInvoke.DisplayConfigGetDeviceInfo(ref request.header) == 0
            ? (request.monitorFriendlyDeviceName.ToString(), request.monitorDevicePath.ToString(), request.outputTechnology)
            : (string.Empty, string.Empty, default);
    }

    private static bool WithPhysicalMonitor(DisplayMonitorDevice monitor, Func<HANDLE, bool> action)
    {
        var hmonitor = FindMonitorHandle(monitor.GdiDeviceName);
        if (hmonitor == HMONITOR.Null ||
            !PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(hmonitor, out var count) ||
            count == 0)
        {
            return false;
        }

        var physical = new PHYSICAL_MONITOR[count];
        if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(hmonitor, physical))
        {
            return false;
        }

        try
        {
            var index = Math.Clamp(monitor.PhysicalIndex, 0, physical.Length - 1);
            return action(physical[index].hPhysicalMonitor);
        }
        finally
        {
            PInvoke.DestroyPhysicalMonitors(physical);
        }
    }

    private static HMONITOR FindMonitorHandle(string gdiDeviceName)
    {
        var found = HMONITOR.Null;
        unsafe
        {
            PInvoke.EnumDisplayMonitors(HDC.Null, (RECT?)null, (monitor, _, _, _) =>
            {
                var info = new MONITORINFOEXW();
                info.monitorInfo.cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>();
                if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info) &&
                    string.Equals(info.szDevice.ToString(), gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    found = monitor;
                    return false;
                }

                return true;
            }, default);
        }

        return found;
    }
}
