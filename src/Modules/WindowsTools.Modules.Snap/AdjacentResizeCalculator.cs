namespace WindowsTools.Modules.Snap;

/// <summary>
/// Computes synchronized resize rectangles when dragging a shared border between two adjacent windows.
/// </summary>
public static class AdjacentResizeCalculator
{
    /// <summary>
    /// Resizes two horizontally adjacent windows (<paramref name="left"/> and <paramref name="right"/>)
    /// when their shared vertical border is moved by <paramref name="deltaX"/> pixels,
    /// clamping to <paramref name="minLeftWidth"/> and <paramref name="minRightWidth"/>.
    /// </summary>
    public static (SnapRect Left, SnapRect Right) ResizeHorizontalPair(
        SnapRect left,
        SnapRect right,
        int deltaX,
        int minLeftWidth = 200,
        int minRightWidth = 200)
    {
        var maxGrowLeft = Math.Max(0, right.Width - minRightWidth);
        var maxShrinkLeft = Math.Max(0, left.Width - minLeftWidth);
        var clampedDelta = Math.Clamp(deltaX, -maxShrinkLeft, maxGrowLeft);

        var newLeft = left with { Width = left.Width + clampedDelta };
        var newRight = right with
        {
            Left = right.Left + clampedDelta,
            Width = right.Width - clampedDelta,
        };

        return (newLeft, newRight);
    }

    /// <summary>
    /// Resizes two vertically adjacent windows (<paramref name="top"/> and <paramref name="bottom"/>)
    /// when their shared horizontal border is moved by <paramref name="deltaY"/> pixels,
    /// clamping to <paramref name="minTopHeight"/> and <paramref name="minBottomHeight"/>.
    /// </summary>
    public static (SnapRect Top, SnapRect Bottom) ResizeVerticalPair(
        SnapRect top,
        SnapRect bottom,
        int deltaY,
        int minTopHeight = 150,
        int minBottomHeight = 150)
    {
        var maxGrowTop = Math.Max(0, bottom.Height - minBottomHeight);
        var maxShrinkTop = Math.Max(0, top.Height - minTopHeight);
        var clampedDelta = Math.Clamp(deltaY, -maxShrinkTop, maxGrowTop);

        var newTop = top with { Height = top.Height + clampedDelta };
        var newBottom = bottom with
        {
            Top = bottom.Top + clampedDelta,
            Height = bottom.Height - clampedDelta,
        };

        return (newTop, newBottom);
    }
}
