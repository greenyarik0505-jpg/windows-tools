namespace WindowsTools.Modules.Input;

/// <summary>
/// Decides when the window under the cursor has been hovered long enough to receive focus (#82).
/// Pure logic with an injectable clock, so it can be tested without a real mouse.
/// </summary>
public sealed class FocusFollowsMouseTracker(TimeSpan delay, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private nint _pendingWindow;
    private long _pendingSince;
    private nint _focusedWindow;

    /// <summary>
    /// Records that the cursor is over <paramref name="window"/>.
    /// </summary>
    /// <param name="window">The top-level window under the cursor, or 0 when there is none.</param>
    /// <returns>The window to focus, or <see langword="null"/> while it is too early or unchanged.</returns>
    public nint? OnCursorOverWindow(nint window)
    {
        if (window == 0)
        {
            _pendingWindow = 0;
            return null;
        }

        var now = _timeProvider.GetTimestamp();
        if (window != _pendingWindow)
        {
            _pendingWindow = window;
            _pendingSince = now;
            return null;
        }

        if (window == _focusedWindow)
        {
            return null;
        }

        if (_timeProvider.GetElapsedTime(_pendingSince, now) < delay)
        {
            return null;
        }

        _focusedWindow = window;
        return window;
    }

    /// <summary>
    /// Forgets the pending and focused windows, for example when the feature is turned off.
    /// </summary>
    public void Reset()
    {
        _pendingWindow = 0;
        _focusedWindow = 0;
    }
}
