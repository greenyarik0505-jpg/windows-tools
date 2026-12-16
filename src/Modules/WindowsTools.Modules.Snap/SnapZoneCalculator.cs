namespace WindowsTools.Modules.Snap;

/// <summary>
/// Computes gap-free snap rectangles from a monitor work area and cycles presets on repeated presses.
/// </summary>
public static class SnapZoneCalculator
{
    /// <summary>
    /// Calculates the target <see cref="SnapRect"/> for a preset within <paramref name="workArea"/>.
    /// </summary>
    public static SnapRect Calculate(SnapRect workArea, SnapPreset preset)
    {
        var halfW = workArea.Width / 2;
        var halfH = workArea.Height / 2;
        var thirdW = workArea.Width / 3;
        var twoThirdsW = (workArea.Width * 2) / 3;

        return preset switch
        {
            SnapPreset.LeftHalf => new(workArea.Left, workArea.Top, halfW, workArea.Height),
            SnapPreset.RightHalf => new(workArea.Left + halfW, workArea.Top, workArea.Width - halfW, workArea.Height),
            SnapPreset.TopHalf => new(workArea.Left, workArea.Top, workArea.Width, halfH),
            SnapPreset.BottomHalf => new(workArea.Left, workArea.Top + halfH, workArea.Width, workArea.Height - halfH),

            SnapPreset.LeftThird => new(workArea.Left, workArea.Top, thirdW, workArea.Height),
            SnapPreset.CenterThird => new(workArea.Left + thirdW, workArea.Top, twoThirdsW - thirdW, workArea.Height),
            SnapPreset.RightThird => new(workArea.Left + twoThirdsW, workArea.Top, workArea.Width - twoThirdsW, workArea.Height),
            SnapPreset.LeftTwoThirds => new(workArea.Left, workArea.Top, twoThirdsW, workArea.Height),
            SnapPreset.RightTwoThirds => new(workArea.Left + thirdW, workArea.Top, workArea.Width - thirdW, workArea.Height),

            SnapPreset.TopLeftQuarter => new(workArea.Left, workArea.Top, halfW, halfH),
            SnapPreset.TopRightQuarter => new(workArea.Left + halfW, workArea.Top, workArea.Width - halfW, halfH),
            SnapPreset.BottomLeftQuarter => new(workArea.Left, workArea.Top + halfH, halfW, workArea.Height - halfH),
            SnapPreset.BottomRightQuarter => new(workArea.Left + halfW, workArea.Top + halfH, workArea.Width - halfW, workArea.Height - halfH),

            SnapPreset.Center => CalculateCenter(workArea),
            SnapPreset.Maximize => workArea,
            _ => workArea,
        };
    }

    /// <summary>
    /// Returns the next preset in a cycle when the same directional snap action is triggered repeatedly.
    /// </summary>
    public static SnapPreset NextInCycle(SnapPreset? current, SnapPreset requested) => requested switch
    {
        SnapPreset.LeftHalf => current switch
        {
            SnapPreset.LeftHalf => SnapPreset.LeftTwoThirds,
            SnapPreset.LeftTwoThirds => SnapPreset.LeftThird,
            _ => SnapPreset.LeftHalf,
        },
        SnapPreset.RightHalf => current switch
        {
            SnapPreset.RightHalf => SnapPreset.RightTwoThirds,
            SnapPreset.RightTwoThirds => SnapPreset.RightThird,
            _ => SnapPreset.RightHalf,
        },
        _ => requested,
    };

    /// <summary>
    /// Adjusts a target visual rectangle to compensate for DWM invisible frame borders.
    /// </summary>
    public static SnapRect CompensateFrameMargins(
        SnapRect targetVisual,
        SnapRect windowRect,
        SnapRect extendedFrameRect)
    {
        var leftMargin = extendedFrameRect.Left - windowRect.Left;
        var topMargin = extendedFrameRect.Top - windowRect.Top;
        var rightMargin = windowRect.Right - extendedFrameRect.Right;
        var bottomMargin = windowRect.Bottom - extendedFrameRect.Bottom;

        return new SnapRect(
            targetVisual.Left - leftMargin,
            targetVisual.Top - topMargin,
            targetVisual.Width + leftMargin + rightMargin,
            targetVisual.Height + topMargin + bottomMargin);
    }

    /// <summary>
    /// Restores the pre-snap size of a window that the user starts dragging, keeping the cursor at the
    /// same relative horizontal position on the title bar and keeping the current top edge.
    /// </summary>
    /// <param name="current">The current (snapped) window rectangle.</param>
    /// <param name="original">The window rectangle before it was snapped.</param>
    /// <param name="cursorX">The cursor X coordinate in screen pixels.</param>
    public static SnapRect RestoreSizeUnderCursor(SnapRect current, SnapRect original, int cursorX)
    {
        if (current.Width <= 0)
        {
            return current with { Width = original.Width, Height = original.Height };
        }

        var ratio = Math.Clamp((cursorX - current.Left) / (double)current.Width, 0, 1);
        var left = cursorX - (int)Math.Round(original.Width * ratio);
        return new SnapRect(left, current.Top, original.Width, original.Height);
    }

    private static SnapRect CalculateCenter(SnapRect workArea)
    {
        var width = (int)Math.Round(workArea.Width * 0.65);
        var height = (int)Math.Round(workArea.Height * 0.75);
        var left = workArea.Left + ((workArea.Width - width) / 2);
        var top = workArea.Top + ((workArea.Height - height) / 2);
        return new SnapRect(left, top, width, height);
    }
}
