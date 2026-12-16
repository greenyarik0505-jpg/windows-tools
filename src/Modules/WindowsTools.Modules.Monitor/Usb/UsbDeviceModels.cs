namespace WindowsTools.Modules.Monitor.Usb;

/// <summary>External USB device tracked by the monitor.</summary>
public sealed record UsbDeviceEntry(
    string Id,
    string InstanceId,
    string Name,
    string? Manufacturer = null);

/// <summary>Recent USB connect or disconnect event.</summary>
public sealed record UsbDeviceChangeNotice(
    UsbDeviceEntry Device,
    bool IsConnected,
    DateTimeOffset OccurredAtUtc);

/// <summary>Filters out internal USB hubs, composite sub-interfaces, and system controllers.</summary>
public static class UsbDeviceClassifier
{
    private static readonly string[] _excludedIdTokens =
    [
        "ROOT_HUB",
        "&MI_",
        "&LAMPARRAY",
        "VID_0000"
    ];

    private static readonly string[] _excludedNameTokens =
    [
        "USB Root Hub",
        "Generic USB Hub",
        "Generic SuperSpeed USB Hub",
        "Host Controller",
        "USB Attached SCSI",
        "USB Printing Support"
    ];

    /// <summary>Returns <see langword="true"/> only for external user-facing USB devices.</summary>
    public static bool ShouldTrackDevice(string? instanceId, string? name)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (!instanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) &&
            !instanceId.StartsWith(@"\\?\USB#", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var token in _excludedIdTokens)
        {
            if (instanceId.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var token in _excludedNameTokens)
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Extracts short VID/PID label (e.g. <c>VID_046D&amp;PID_C336</c>) when present.</summary>
    public static string? ExtractHardwareIdTag(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return null;
        }

        foreach (var part in instanceId.Split(['\\', '#'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("VID_", StringComparison.OrdinalIgnoreCase))
            {
                return part;
            }
        }

        return null;
    }
}
