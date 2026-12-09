namespace WindowsTools.Modules.Snap;

/// <summary>
/// Predefined window snap target presets.
/// </summary>
public enum SnapPreset
{
    LeftHalf,
    RightHalf,
    TopHalf,
    BottomHalf,
    LeftThird,
    CenterThird,
    RightThird,
    LeftTwoThirds,
    RightTwoThirds,
    TopLeftQuarter,
    TopRightQuarter,
    BottomLeftQuarter,
    BottomRightQuarter,
    Center,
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
