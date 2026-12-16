using WindowsTools.Core.Hotkeys;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Filters out switch chatter on worn mice and keyboards: a release followed by a new press of the same
/// key/button within a short window (#81).
/// </summary>
/// <remarks>
/// Chatter shows up as a fast up→down sequence. Keyboard auto-repeat (down, down, down… every ~33 ms
/// without an up in between) is deliberately left alone. Times come from
/// <see cref="TimeProvider.GetTimestamp"/>, a monotonic clock, so wall-clock changes cannot break it.
/// </remarks>
/// <param name="minInterval">A press that comes sooner than this after the previous release is chatter.</param>
/// <param name="timeProvider">Clock; tests replace it.</param>
public sealed class InputDebounceFilter(TimeSpan minInterval, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<int, InputState> _states = [];

    /// <summary>
    /// Decides whether a key/button transition should reach applications.
    /// </summary>
    /// <param name="inputCode">Virtual-key code or mouse button identifier.</param>
    /// <param name="isDown"><see langword="true"/> for a press, <see langword="false"/> for a release.</param>
    /// <returns><see langword="false"/> when the transition is chatter and must be swallowed.</returns>
    public bool ShouldAllow(int inputCode, bool isDown)
    {
        var now = _timeProvider.GetTimestamp();
        _states.TryGetValue(inputCode, out var state);

        if (isDown)
        {
            if (state.IsDown)
            {
                // Auto-repeat: the key is still held, so this is not chatter.
                return !state.IsSuppressed;
            }

            var isChatter = state.LastReleaseTimestamp is { } lastUp &&
                _timeProvider.GetElapsedTime(lastUp, now) < minInterval;
            _states[inputCode] = state with { IsDown = true, IsSuppressed = isChatter };
            return !isChatter;
        }

        // The release of a swallowed press is swallowed too, so applications never see an unmatched up.
        // Every release restarts the window, so a burst of bounces is filtered as a whole.
        _states[inputCode] = new InputState(IsDown: false, IsSuppressed: false, LastReleaseTimestamp: now);
        return !state.IsSuppressed;
    }

    private readonly record struct InputState(bool IsDown, bool IsSuppressed, long? LastReleaseTimestamp);
}

/// <summary>
/// Protects against accidental window/app closure by requiring a second press of Alt+F4 / Ctrl+W / Ctrl+Q
/// within a short confirmation window (#84).
/// </summary>
/// <remarks>
/// The first press is remembered per target, so a press in one window never confirms closing another.
/// Uses the monotonic <see cref="TimeProvider.GetTimestamp"/> clock.
/// </remarks>
/// <param name="confirmWindow">How long the first press stays armed.</param>
/// <param name="timeProvider">Clock; tests replace it.</param>
public sealed class CloseProtectionGuard(TimeSpan confirmWindow, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<nint, long> _firstPressAt = [];

    /// <summary>
    /// Records a close shortcut for <paramref name="target"/> and decides whether it may close.
    /// </summary>
    /// <param name="target">
    /// The window handle (Alt+F4, Ctrl+W) or another stable per-application key such as the process id (Ctrl+Q).
    /// </param>
    /// <returns><see langword="true"/> on the confirming second press for the same target.</returns>
    public bool ShouldAllowClose(nint target)
    {
        var now = _timeProvider.GetTimestamp();
        foreach (var stale in _firstPressAt.Where(p => _timeProvider.GetElapsedTime(p.Value, now) > confirmWindow).ToList())
        {
            _firstPressAt.Remove(stale.Key);
        }

        if (_firstPressAt.Remove(target))
        {
            return true;
        }

        _firstPressAt[target] = now;
        return false;
    }
}

/// <summary>
/// Maps a single physical key (e.g. CapsLock) to a Hyper/Super modifier combination (#83).
/// </summary>
public static class SuperKeyMapper
{
    /// <summary>
    /// Gets the modifier combination (Ctrl+Alt+Shift) that the Super key stands for.
    /// </summary>
    /// <remarks>
    /// The Windows key is left out on purpose: injecting it on its own opens the Start menu.
    /// </remarks>
    public static HotkeyModifiers SuperModifiers =>
        HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

    /// <summary>
    /// Gets the virtual keys of <see cref="SuperModifiers"/> in the order they are pressed.
    /// </summary>
    public static IReadOnlyList<int> ToVirtualKeys() => [0x11, 0x12, 0x10];
}

/// <summary>
/// Maps a 3-finger touchpad tap/click to a middle mouse button click (#85).
/// </summary>
public static class TouchpadThreeFingerMapper
{
    /// <summary><c>WM_MBUTTONDOWN</c>.</summary>
    public const int MiddleButtonDownMessage = 0x0207;

    /// <summary><c>WM_MBUTTONUP</c>.</summary>
    public const int MiddleButtonUpMessage = 0x0208;

    /// <summary>Returns <see langword="true"/> when a tap used exactly three fingers.</summary>
    public static bool IsThreeFingerTap(int pointerCount) => pointerCount == 3;
}
