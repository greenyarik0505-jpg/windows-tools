namespace WindowsTools.Modules.Input;

/// <summary>
/// Transforms mouse wheel deltas for natural/inverted scrolling and Shift-to-horizontal scrolling (#77),
/// smooth/linear interpolation (#78), pointer acceleration (#79), and extra mouse button mapping (#80).
/// </summary>
public static class MouseScrollTransformer
{
    /// <summary>
    /// Converts a wheel delta into vertical and horizontal scroll amounts.
    /// </summary>
    /// <param name="wheelDelta">The raw wheel delta.</param>
    /// <param name="isShiftHeld">Whether Shift is held.</param>
    /// <param name="invertVertical">Inverts vertical scrolling only; horizontal scrolling keeps its direction.</param>
    /// <param name="horizontalWithShift">Whether Shift turns the wheel into horizontal scrolling.</param>
    public static (int VerticalDelta, int HorizontalDelta) Transform(
        int wheelDelta,
        bool isShiftHeld,
        bool invertVertical,
        bool horizontalWithShift)
    {
        if (horizontalWithShift && isShiftHeld)
        {
            return (0, wheelDelta);
        }

        return (invertVertical ? -wheelDelta : wheelDelta, 0);
    }
}

/// <summary>
/// Linearly interpolates a scroll delta into smooth sub-steps (#78).
/// </summary>
public sealed class SmoothScrollInterpolator(int steps = 6)
{
    private readonly int _steps = Math.Max(1, steps);

    /// <summary>
    /// Splits <paramref name="totalDelta"/> into equal steps whose sum is exactly the total.
    /// </summary>
    public IReadOnlyList<int> SplitDelta(int totalDelta)
    {
        var baseStep = totalDelta / _steps;
        var remainder = totalDelta % _steps;
        var result = new int[_steps];

        for (var i = 0; i < _steps; i++)
        {
            result[i] = baseStep + (i < Math.Abs(remainder) ? Math.Sign(remainder) : 0);
        }

        return result;
    }
}

/// <summary>
/// Maps extra mouse buttons (XBUTTON1/XBUTTON2) to actions (#80).
/// </summary>
public sealed class MouseButtonMapper
{
    private readonly Dictionary<int, string> _bindings = new()
    {
        [1] = "BrowserBack",
        [2] = "BrowserForward",
    };

    /// <summary>Binds an extra mouse button (1 = XBUTTON1, 2 = XBUTTON2) to an action id.</summary>
    public void SetBinding(int xButton, string actionId) => _bindings[xButton] = actionId;

    /// <summary>Returns the action bound to the button, or <see langword="null"/>.</summary>
    public string? ResolveAction(int xButton) =>
        _bindings.TryGetValue(xButton, out var action) ? action : null;
}
