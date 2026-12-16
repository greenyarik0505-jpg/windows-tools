using WindowsTools.Core.Hotkeys;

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

/// <summary>
/// What to do with an incoming wheel event (#77).
/// </summary>
public enum WheelTransform
{
    /// <summary>Keep the original event.</summary>
    None,

    /// <summary>Replace it with a vertical wheel of the opposite sign.</summary>
    InvertVertical,

    /// <summary>Replace it with a horizontal wheel of the same delta.</summary>
    Horizontal,
}

/// <summary>
/// Decides how the wheel should be transformed from the user's settings (#77).
/// </summary>
public static class MouseWheelRouter
{
    /// <summary><c>WM_MOUSEWHEEL</c>.</summary>
    public const int VerticalWheelMessage = 0x020A;

    /// <summary>
    /// Decides whether a wheel event is passed through, inverted, or turned into horizontal scrolling.
    /// </summary>
    /// <param name="message">The mouse message.</param>
    /// <param name="delta">The wheel delta.</param>
    /// <param name="shiftHeld">Whether Shift is held.</param>
    /// <param name="invertVertical">Whether vertical scrolling is inverted.</param>
    /// <param name="horizontalWithShift">Whether Shift turns the wheel into horizontal scrolling.</param>
    public static WheelTransform Decide(
        int message,
        int delta,
        bool shiftHeld,
        bool invertVertical,
        bool horizontalWithShift)
    {
        if (message != VerticalWheelMessage || delta == 0)
        {
            return WheelTransform.None;
        }

        if (horizontalWithShift && shiftHeld)
        {
            return WheelTransform.Horizontal;
        }

        return invertVertical ? WheelTransform.InvertVertical : WheelTransform.None;
    }
}

/// <summary>
/// Turns the user's per-button text into a key chord and back into virtual keys (#80).
/// </summary>
public static class MouseButtonMapping
{
    /// <summary>XBUTTON1, usually the "back" thumb button.</summary>
    public const int BackButton = 1;

    /// <summary>XBUTTON2, usually the "forward" thumb button.</summary>
    public const int ForwardButton = 2;

    /// <summary>
    /// Returns the chord configured for <paramref name="xButton"/>, or <see langword="null"/> when
    /// the text is empty or invalid (the button then keeps its native behaviour).
    /// </summary>
    public static HotkeyGesture? Resolve(int xButton, string? backMapping, string? forwardMapping)
    {
        var text = xButton switch
        {
            BackButton => backMapping,
            ForwardButton => forwardMapping,
            _ => null,
        };

        return HotkeyGesture.TryParse(text, out var gesture) ? gesture : null;
    }

    /// <summary>
    /// Expands a gesture into the virtual keys to press: modifiers first, the main key last.
    /// </summary>
    public static int[] ToVirtualKeys(HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        var keys = new List<int>(5);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            keys.Add(0x11);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            keys.Add(0x12);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            keys.Add(0x10);
        }

        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            keys.Add(0x5B);
        }

        keys.Add(gesture.VirtualKey);
        return [.. keys];
    }
}
