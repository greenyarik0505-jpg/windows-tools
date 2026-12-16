namespace WindowsTools.Core.Hooks;

/// <summary>
/// Event data for a low-level keyboard hook (<c>WH_KEYBOARD_LL</c>).
/// </summary>
/// <param name="VirtualKey">The Win32 virtual key code.</param>
/// <param name="ScanCode">The hardware scan code.</param>
/// <param name="IsKeyDown"><see langword="true"/> for key down/syskeydown; <see langword="false"/> for key up.</param>
/// <param name="IsExtended"><see langword="true"/> if the key is an extended key.</param>
/// <param name="IsInjected"><see langword="true"/> if the event was injected.</param>
public sealed record KeyboardHookEvent(
    int VirtualKey,
    int ScanCode,
    bool IsKeyDown,
    bool IsExtended,
    bool IsInjected)
{
    /// <summary>
    /// Gets or sets a value indicating whether an interceptor swallowed the event.
    /// The hook returns without passing it to the focused application.
    /// </summary>
    public bool Handled { get; set; }
}

/// <summary>
/// Event data for a low-level mouse hook (<c>WH_MOUSE_LL</c>).
/// </summary>
/// <param name="Message">The Win32 mouse message (e.g. <c>WM_MOUSEMOVE</c>, <c>WM_LBUTTONDOWN</c>).</param>
/// <param name="X">The X coordinate in screen pixels.</param>
/// <param name="Y">The Y coordinate in screen pixels.</param>
/// <param name="MouseData">Additional mouse data (such as wheel delta or XBUTTON).</param>
/// <param name="IsInjected"><see langword="true"/> if the event was injected.</param>
public sealed record MouseHookEvent(
    int Message,
    int X,
    int Y,
    int MouseData,
    bool IsInjected)
{
    /// <summary>
    /// Gets or sets a value indicating whether an interceptor swallowed the event.
    /// The hook returns without passing it to the focused application.
    /// </summary>
    public bool Handled { get; set; }
}

/// <summary>
/// Event data for a WinEvent hook (<c>SetWinEventHook</c>).
/// </summary>
/// <param name="EventType">The WinEvent constant (e.g. <c>EVENT_SYSTEM_FOREGROUND</c>).</param>
/// <param name="Hwnd">The window handle associated with the event.</param>
/// <param name="ObjectId">The object identifier.</param>
/// <param name="ChildId">The child identifier.</param>
/// <param name="ThreadId">The thread that generated the event.</param>
/// <param name="Timestamp">The event timestamp in milliseconds.</param>
public sealed record WinEventHookEvent(
    uint EventType,
    nint Hwnd,
    int ObjectId,
    int ChildId,
    uint ThreadId,
    uint Timestamp);
