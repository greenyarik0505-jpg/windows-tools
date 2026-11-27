namespace WindowsTools.Modules.Capture.Screenshots;

/// <summary>
/// Supported screenshot capture modes.
/// </summary>
public enum ScreenshotMode
{
    /// <summary>User-selected rectangular region.</summary>
    Region = 0,

    /// <summary>Active or selected window.</summary>
    Window = 1,

    /// <summary>Entire monitor or virtual desktop.</summary>
    FullScreen = 2
}

/// <summary>
/// Represents a rectangle in integer pixel coordinates.
/// </summary>
public readonly record struct CaptureRect(int X, int Y, int Width, int Height);

/// <summary>
/// Converts DIP selection bounds into physical pixel bounds on mixed-DPI displays.
/// </summary>
public static class DpiCoordinateConverter
{
    /// <summary>
    /// Converts a DIP rectangle to physical pixels using the monitor DPI.
    /// </summary>
    public static CaptureRect DipToPhysical(double dipX, double dipY, double dipWidth, double dipHeight, int dpi)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dpi, 0);
        var scale = dpi / 96.0;
        return new CaptureRect(
            (int)Math.Round(dipX * scale),
            (int)Math.Round(dipY * scale),
            Math.Max(1, (int)Math.Round(dipWidth * scale)),
            Math.Max(1, (int)Math.Round(dipHeight * scale)));
    }
}
