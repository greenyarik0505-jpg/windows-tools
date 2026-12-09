namespace WindowsTools.Modules.Input;

/// <summary>
/// Transforms mouse wheel deltas for natural/inverted scrolling and Shift-to-horizontal scrolling (#77),
/// smooth/linear interpolation (#78), pointer acceleration (#79), and extra mouse button mapping (#80).
/// </summary>
public static class MouseScrollTransformer
{
    public static (int VerticalDelta, int HorizontalDelta) Transform(
        int wheelDelta,
        bool isShiftHeld,
        bool invertVertical,
        bool horizontalWithShift)
    {
        if (horizontalWithShift && isShiftHeld)
        {
            return (0, invertVertical ? -wheelDelta : wheelDelta);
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

    public void SetBinding(int xButton, string actionId) => _bindings[xButton] = actionId;

    public string? ResolveAction(int xButton) =>
        _bindings.TryGetValue(xButton, out var action) ? action : null;
}
