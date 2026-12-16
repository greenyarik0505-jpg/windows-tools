using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Persisted custom screen placement for the Island overlay.
/// </summary>
public sealed class IslandPlacementSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Gets or sets whether the user dragged the Island to a custom spot.</summary>
    public bool HasCustomPosition { get; set; }

    /// <summary>Gets or sets the target monitor's physical left coordinate.</summary>
    public int MonitorLeft { get; set; }

    /// <summary>Gets or sets the target monitor's physical top coordinate.</summary>
    public int MonitorTop { get; set; }

    /// <summary>Gets or sets horizontal center position normalized to [0, 1] across the monitor width.</summary>
    public double CenterRatioX { get; set; } = 0.5;

    /// <summary>Gets or sets distance from the top edge of the monitor in device-independent pixels.</summary>
    public double TopOffsetDip { get; set; } = 8;
}

/// <summary>
/// Computes top-center or user-dragged screen coordinates for the Island overlay across monitors and DPI scales.
/// </summary>
public static class IslandPlacementCalculator
{
    /// <summary>
    /// Computes the physical top-left position for a centered top-edge overlay clamped within <paramref name="monitorBounds"/>.
    /// </summary>
    /// <param name="monitorBounds">Target monitor bounds in physical pixels.</param>
    /// <param name="overlayWidth">Overlay width in physical pixels.</param>
    /// <param name="overlayHeight">Overlay height in physical pixels.</param>
    /// <param name="topOffset">Distance from the top edge of the monitor in physical pixels.</param>
    public static PixelPoint ComputeTopCenterPosition(
        PixelRect monitorBounds,
        int overlayWidth,
        int overlayHeight,
        int topOffset)
    {
        var maxX = Math.Max(monitorBounds.Left, monitorBounds.Right - overlayWidth);
        var centeredX = monitorBounds.Left + ((monitorBounds.Width - overlayWidth) / 2);
        var clampedX = Math.Clamp(centeredX, monitorBounds.Left, maxX);

        var maxY = Math.Max(monitorBounds.Top, monitorBounds.Bottom - overlayHeight);
        var desiredY = monitorBounds.Top + Math.Max(0, topOffset);
        var clampedY = Math.Clamp(desiredY, monitorBounds.Top, maxY);

        return new PixelPoint(clampedX, clampedY);
    }

    /// <summary>
    /// Computes the overlay position, honoring custom dragged coordinates when set and clamping inside <paramref name="monitorBounds"/>.
    /// </summary>
    public static PixelPoint ComputePosition(
        PixelRect monitorBounds,
        int overlayWidth,
        int overlayHeight,
        int defaultTopOffsetPx,
        IslandPlacementSettings? placement,
        double scale)
    {
        if (placement is null || !placement.HasCustomPosition)
        {
            return ComputeTopCenterPosition(monitorBounds, overlayWidth, overlayHeight, defaultTopOffsetPx);
        }

        var safeScale = scale > 0 ? scale : 1.0;
        var ratioX = Math.Clamp(placement.CenterRatioX, 0.0, 1.0);
        var centerX = monitorBounds.Left + (int)Math.Round(monitorBounds.Width * ratioX);
        var desiredX = centerX - (overlayWidth / 2);
        var desiredY = monitorBounds.Top + (int)Math.Round(Math.Max(0, placement.TopOffsetDip) * safeScale);

        return ClampToBounds(monitorBounds, desiredX, desiredY, overlayWidth, overlayHeight);
    }

    /// <summary>
    /// Clamps a desired physical window top-left coordinate within <paramref name="monitorBounds"/>.
    /// </summary>
    public static PixelPoint ClampToBounds(
        PixelRect monitorBounds,
        int desiredX,
        int desiredY,
        int overlayWidth,
        int overlayHeight)
    {
        var maxX = Math.Max(monitorBounds.Left, monitorBounds.Right - overlayWidth);
        var maxY = Math.Max(monitorBounds.Top, monitorBounds.Bottom - overlayHeight);
        return new PixelPoint(
            Math.Clamp(desiredX, monitorBounds.Left, maxX),
            Math.Clamp(desiredY, monitorBounds.Top, maxY));
    }

    /// <summary>
    /// Converts a dragged physical window coordinate into a DPI-independent custom placement anchor.
    /// </summary>
    public static IslandPlacementSettings ComputeCustomAnchor(
        PixelRect monitorBounds,
        int windowX,
        int windowY,
        int overlayWidth,
        double scale)
    {
        var safeScale = scale > 0 ? scale : 1.0;
        var width = Math.Max(1, monitorBounds.Width);
        var centerX = windowX + (overlayWidth / 2.0);
        var ratioX = Math.Clamp((centerX - monitorBounds.Left) / width, 0.0, 1.0);
        var topOffsetDip = Math.Max(0, windowY - monitorBounds.Top) / safeScale;

        return new IslandPlacementSettings
        {
            SchemaVersion = 1,
            HasCustomPosition = true,
            CenterRatioX = ratioX,
            TopOffsetDip = topOffsetDip,
        };
    }
}
