using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Graphics.Gdi;

namespace WindowsTools.Interop;

/// <summary>
/// HDR state of one active display target as Windows reports it.
/// </summary>
/// <param name="Id">Monitor device path, or the adapter and target ids when the path is unknown.</param>
/// <param name="FriendlyName">Name from the monitor EDID, or empty when the monitor does not report one.</param>
/// <param name="IsHdrSupported">Whether the display can run in HDR mode.</param>
/// <param name="IsHdrActive">Whether HDR is currently on (Settings, System, Display, Use HDR).</param>
/// <param name="SdrWhiteLevelNits">
/// Brightness at which SDR white is shown while HDR is on (the "SDR content brightness" setting), or <c>null</c>
/// when Windows does not report it.
/// </param>
public sealed record HdrDisplayStatus(
    string Id,
    string FriendlyName,
    bool IsHdrSupported,
    bool IsHdrActive,
    double? SdrWhiteLevelNits);

/// <summary>
/// Reads the HDR (advanced colour) state of the active displays. Read-only: it never changes display settings.
/// </summary>
public interface IHdrDisplayInterop
{
    /// <summary>
    /// Gets the HDR state of every active display target. Returns an empty list when it cannot be read.
    /// </summary>
    IReadOnlyList<HdrDisplayStatus> GetDisplays();
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IHdrDisplayInterop"/> using the documented CCD queries
/// <c>DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO(_2)</c> and <c>DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL</c>.
/// </summary>
public sealed class HdrDisplayInterop : IHdrDisplayInterop
{
    /// <inheritdoc />
    public IReadOnlyList<HdrDisplayStatus> GetDisplays()
    {
        var paths = DisplayMonitorInterop.QueryActivePaths();
        var result = new List<HdrDisplayStatus>(paths.Length);

        foreach (var path in paths)
        {
            var target = path.targetInfo;
            var (friendlyName, devicePath, _) = DisplayMonitorInterop.GetTargetName(target);
            var id = string.IsNullOrEmpty(devicePath)
                ? $"{target.adapterId.HighPart:X8}{target.adapterId.LowPart:X8}#{target.id}"
                : devicePath;

            var (supported, active) = ReadHdrState(target);
            result.Add(new HdrDisplayStatus(id, friendlyName, supported, active, ReadSdrWhiteLevelNits(target)));
        }

        return result;
    }

    /// <summary>
    /// Converts the raw <c>SDRWhiteLevel</c> value to nits: Microsoft documents it as a multiplier of 80 nits, times 1000.
    /// </summary>
    internal static double SdrWhiteLevelToNits(uint sdrWhiteLevel) => sdrWhiteLevel / 1000.0 * 80.0;

    private static (bool Supported, bool Active) ReadHdrState(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        // The _2 query (Windows 11 24H2+) tells HDR apart from "wide colour on an SDR display" directly.
        var info2 = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
        {
            header = Header(target, DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>()),
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(ref info2.header) == 0)
        {
            return (info2.highDynamicRangeSupported,
                info2.activeColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE.DISPLAYCONFIG_ADVANCED_COLOR_MODE_HDR);
        }

        // Older builds: advanced colour that is not "wide colour enforced" means HDR.
        var info = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
        {
            header = Header(target, DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>()),
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(ref info.header) != 0)
        {
            return (false, false);
        }

        var supported = info.advancedColorSupported && !info.wideColorEnforced;
        return (supported, supported && info.advancedColorEnabled && !info.advancedColorForceDisabled);
    }

    private static double? ReadSdrWhiteLevelNits(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var level = new DISPLAYCONFIG_SDR_WHITE_LEVEL
        {
            header = Header(target, DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>()),
        };

        return PInvoke.DisplayConfigGetDeviceInfo(ref level.header) == 0 && level.SDRWhiteLevel > 0
            ? SdrWhiteLevelToNits(level.SDRWhiteLevel)
            : null;
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header(
        DISPLAYCONFIG_PATH_TARGET_INFO target,
        DISPLAYCONFIG_DEVICE_INFO_TYPE type,
        int size) => new()
        {
            type = type,
            size = (uint)size,
            adapterId = target.adapterId,
            id = target.id,
        };
}
