namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Modifier keys that can be combined with a virtual key in a global hotkey.
/// Values match Win32 <c>MOD_*</c> flags.
/// </summary>
[Flags]
public enum HotkeyModifiers
{
    /// <summary>
    /// No modifier keys.
    /// </summary>
    None = 0,

    /// <summary>
    /// The Alt key (<c>MOD_ALT</c>).
    /// </summary>
    Alt = 0x0001,

    /// <summary>
    /// The Control key (<c>MOD_CONTROL</c>).
    /// </summary>
    Control = 0x0002,

    /// <summary>
    /// The Shift key (<c>MOD_SHIFT</c>).
    /// </summary>
    Shift = 0x0004,

    /// <summary>
    /// The Windows logo key (<c>MOD_WIN</c>).
    /// </summary>
    Win = 0x0008,
}
