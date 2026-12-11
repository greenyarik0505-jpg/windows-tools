namespace WindowsTools.Modules.Island.Accessories;

/// <summary>Device category inferred for an accessory icon.</summary>
public enum AccessoryKind
{
    /// <summary>Generic Bluetooth or wireless peripheral.</summary>
    Unknown = 0,

    /// <summary>Headphones, headset, earbuds, or speaker.</summary>
    Audio = 1,

    /// <summary>Wireless mouse or pointing device.</summary>
    Mouse = 2,

    /// <summary>Wireless keyboard.</summary>
    Keyboard = 3,

    /// <summary>Gamepad or controller.</summary>
    Controller = 4
}

/// <summary>Kind of alert surfaced in Island for an accessory.</summary>
public enum AccessoryAlertKind
{
    /// <summary>Accessory just connected to the PC.</summary>
    Connected = 0,

    /// <summary>Accessory battery dropped to or below the low-battery threshold.</summary>
    LowBattery = 1
}

/// <summary>Observed accessory state from Windows device enumeration.</summary>
public sealed record AccessoryDeviceInfo(
    string Id,
    string Name,
    bool IsConnected,
    int? BatteryPercent,
    AccessoryKind Kind = AccessoryKind.Unknown);

/// <summary>Active Island notification banner for an accessory event.</summary>
public sealed record AccessoryBannerState(
    AccessoryDeviceInfo Device,
    AccessoryAlertKind AlertKind,
    DateTimeOffset TriggeredAtUtc);

/// <summary>Validates Windows PnP battery properties and infers device kind without fabricating data.</summary>
public static class AccessoryClassifier
{
    /// <summary>Parses a raw Windows battery property into a valid 0..100 percentage, or <see langword="null"/> if absent or invalid.</summary>
    public static int? ParseBatteryPercent(object? rawValue)
    {
        int parsed;
        switch (rawValue)
        {
            case null:
                return null;
            case byte b:
                parsed = b;
                break;
            case sbyte sb:
                parsed = sb;
                break;
            case short s:
                parsed = s;
                break;
            case ushort us:
                parsed = us;
                break;
            case int i:
                parsed = i;
                break;
            case uint ui when ui <= 100:
                parsed = (int)ui;
                break;
            case long l when l is >= 0 and <= 100:
                parsed = (int)l;
                break;
            default:
                return null;
        }

        return parsed is >= 0 and <= 100 ? parsed : null;
    }

    /// <summary>Infers an <see cref="AccessoryKind"/> from device category metadata and display name.</summary>
    public static AccessoryKind ClassifyKind(string? name, object? rawCategories)
    {
        var categoryText = rawCategories is IEnumerable<string> cats
            ? string.Join(' ', cats)
            : rawCategories?.ToString() ?? string.Empty;

        if (ContainsAny(categoryText, "Audio", "Headset", "Headphones", "Speaker")) { return AccessoryKind.Audio; }
        if (ContainsAny(categoryText, "Mouse", "Pointing")) { return AccessoryKind.Mouse; }
        if (ContainsAny(categoryText, "Keyboard")) { return AccessoryKind.Keyboard; }
        if (ContainsAny(categoryText, "Game", "Controller")) { return AccessoryKind.Controller; }

        var n = name ?? string.Empty;
        if (ContainsAny(n, "AirPods", "Headphones", "Headset", "Buds", "WF-", "WH-", "Audio", "Speaker", "JBL", "Bose", "Sony")) { return AccessoryKind.Audio; }
        if (ContainsAny(n, "Mouse", "MX Master", "MX Anywhere")) { return AccessoryKind.Mouse; }
        if (ContainsAny(n, "Keyboard", "Keychron", "MX Keys")) { return AccessoryKind.Keyboard; }
        if (ContainsAny(n, "Xbox", "DualSense", "Controller", "Gamepad")) { return AccessoryKind.Controller; }
        return AccessoryKind.Unknown;
    }

    /// <summary>Returns the Segoe Fluent Icons glyph matching <paramref name="kind"/>.</summary>
    public static string GetGlyph(AccessoryKind kind) => kind switch
    {
        AccessoryKind.Audio => "\uE7F6",
        AccessoryKind.Mouse => "\uE962",
        AccessoryKind.Keyboard => "\uE765",
        AccessoryKind.Controller => "\uE7FC",
        _ => "\uE702"
    };

    private static bool ContainsAny(string text, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) { return true; }
        }

        return false;
    }
}
