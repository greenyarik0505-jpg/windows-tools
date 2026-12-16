namespace WindowsTools.Modules.Snap;

/// <summary>
/// Identifies a specific monitor configuration so custom zones are persisted per setup.
/// </summary>
/// <param name="MonitorId">Stable monitor device identifier.</param>
/// <param name="Width">Monitor width in pixels.</param>
/// <param name="Height">Monitor height in pixels.</param>
/// <param name="Dpi">Monitor DPI.</param>
public sealed record MonitorLayoutKey(string MonitorId, int Width, int Height, int Dpi)
{
    /// <summary>
    /// Gets the stable key used to persist this layout in settings.
    /// </summary>
    public string ToStorageKey() => $"{MonitorId}|{Width}x{Height}@{Dpi}";
}

/// <summary>
/// Represents a custom snap zone in normalized <c>[0..1]</c> monitor work-area coordinates.
/// </summary>
public sealed record NormalizedZone(string Id, double X, double Y, double Width, double Height)
{
    /// <summary>
    /// Converts this normalized zone into pixel coordinates within <paramref name="workArea"/>.
    /// </summary>
    public SnapRect ToPixelRect(SnapRect workArea)
    {
        var left = workArea.Left + (int)Math.Round(workArea.Width * Math.Clamp(X, 0.0, 1.0));
        var top = workArea.Top + (int)Math.Round(workArea.Height * Math.Clamp(Y, 0.0, 1.0));
        var right = workArea.Left + (int)Math.Round(workArea.Width * Math.Clamp(X + Width, 0.0, 1.0));
        var bottom = workArea.Top + (int)Math.Round(workArea.Height * Math.Clamp(Y + Height, 0.0, 1.0));

        return new SnapRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}

/// <summary>
/// A custom zone layout bound to a specific monitor configuration.
/// </summary>
public sealed record CustomZoneLayout(MonitorLayoutKey MonitorKey, IReadOnlyList<NormalizedZone> Zones)
{
    /// <summary>
    /// Resolves all zones in this layout to pixel rectangles for <paramref name="workArea"/>.
    /// </summary>
    public IReadOnlyList<SnapRect> ResolveZones(SnapRect workArea) =>
        Zones.Select(zone => zone.ToPixelRect(workArea)).ToList();
}
