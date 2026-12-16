namespace WindowsTools.Modules.Snap;

/// <summary>
/// Predefined window snap target presets.
/// </summary>
public enum SnapPreset
{
    /// <summary>Left half of the work area.</summary>
    LeftHalf,
    /// <summary>Right half of the work area.</summary>
    RightHalf,
    /// <summary>Top half of the work area.</summary>
    TopHalf,
    /// <summary>Bottom half of the work area.</summary>
    BottomHalf,
    /// <summary>Left third of the work area.</summary>
    LeftThird,
    /// <summary>Center third of the work area.</summary>
    CenterThird,
    /// <summary>Right third of the work area.</summary>
    RightThird,
    /// <summary>Left two thirds of the work area.</summary>
    LeftTwoThirds,
    /// <summary>Right two thirds of the work area.</summary>
    RightTwoThirds,
    /// <summary>Top left quarter of the work area.</summary>
    TopLeftQuarter,
    /// <summary>Top right quarter of the work area.</summary>
    TopRightQuarter,
    /// <summary>Bottom left quarter of the work area.</summary>
    BottomLeftQuarter,
    /// <summary>Bottom right quarter of the work area.</summary>
    BottomRightQuarter,
    /// <summary>Centered window covering part of the work area.</summary>
    Center,
    /// <summary>The whole work area.</summary>
    Maximize,
}

/// <summary>
/// Represents an integer screen-space rectangle.
/// </summary>
/// <param name="Left">Left coordinate in pixels.</param>
/// <param name="Top">Top coordinate in pixels.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
public readonly record struct SnapRect(int Left, int Top, int Width, int Height)
{
    /// <summary>
    /// Gets the right edge coordinate (<c>Left + Width</c>).
    /// </summary>
    public int Right => Left + Width;

    /// <summary>
    /// Gets the bottom edge coordinate (<c>Top + Height</c>).
    /// </summary>
    public int Bottom => Top + Height;
}
