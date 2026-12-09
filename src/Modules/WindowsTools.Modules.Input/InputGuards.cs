using WindowsTools.Core.Hotkeys;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Filters out accidental duplicate clicks or keystrokes within a configurable debounce window (#81).
/// </summary>
public sealed class InputDebounceFilter(TimeSpan minInterval, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<int, DateTimeOffset> _lastEventTimes = [];

    public bool ShouldAllow(int inputCode)
    {
        var now = _timeProvider.GetUtcNow();
        if (_lastEventTimes.TryGetValue(inputCode, out var last) && (now - last) < minInterval)
        {
            return false;
        }

        _lastEventTimes[inputCode] = now;
        return true;
    }
}

/// <summary>
/// Protects against accidental window/app closure by requiring a second press of Alt+F4 / Ctrl+W / Ctrl+Q
/// within a short confirmation window (#84).
/// </summary>
public sealed class CloseProtectionGuard(TimeSpan confirmWindow, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private DateTimeOffset? _firstPressAt;

    public bool ShouldAllowClose()
    {
        var now = _timeProvider.GetUtcNow();
        if (_firstPressAt is { } first && (now - first) <= confirmWindow)
        {
            _firstPressAt = null;
            return true;
        }

        _firstPressAt = now;
        return false;
    }
}

/// <summary>
/// Maps a single physical key (e.g. CapsLock) to a Hyper/Super modifier combination (#83).
/// </summary>
public static class SuperKeyMapper
{
    public static HotkeyModifiers SuperModifiers =>
        HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win;
}

/// <summary>
/// Maps a 3-finger touchpad tap/click to a middle mouse button click (#85).
/// </summary>
public static class TouchpadThreeFingerMapper
{
    public const int MiddleButtonDownMessage = 0x0207;
    public const int MiddleButtonUpMessage = 0x0208;

    public static bool IsThreeFingerTap(int pointerCount) => pointerCount == 3;
}
