namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Low-level platform backend for registering and receiving global hotkeys.
/// </summary>
public interface IHotkeyBackend : IDisposable
{
    /// <summary>
    /// Raised when a registered hotkey is pressed. The argument is the backend registration ID.
    /// </summary>
    event Action<int>? HotkeyPressed;

    /// <summary>
    /// Registers a global hotkey with the operating system.
    /// </summary>
    /// <param name="id">Unique registration ID.</param>
    /// <param name="modifiers">Modifier flags.</param>
    /// <param name="virtualKey">Win32 virtual key code.</param>
    /// <returns><see langword="true"/> if registration succeeded; <see langword="false"/> if the key is already in use.</returns>
    bool Register(int id, HotkeyModifiers modifiers, int virtualKey);

    /// <summary>
    /// Unregisters a previously registered global hotkey.
    /// </summary>
    /// <param name="id">The registration ID.</param>
    /// <returns><see langword="true"/> if unregistration succeeded; otherwise <see langword="false"/>.</returns>
    bool Unregister(int id);
}
