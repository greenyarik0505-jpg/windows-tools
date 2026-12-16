namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Manages global system-wide hotkeys for modules with conflict detection and UI-thread callback dispatch.
/// </summary>
public interface IHotkeyService
{
    /// <summary>
    /// Registers a global hotkey for a module action.
    /// </summary>
    /// <param name="moduleId">The owning module identifier.</param>
    /// <param name="actionId">The unique action identifier within the module.</param>
    /// <param name="gesture">The key combination to register.</param>
    /// <param name="callback">The callback invoked on the UI synchronization context when the hotkey is pressed.</param>
    /// <returns>A result indicating success or describing the conflict/error.</returns>
    HotkeyRegistrationResult Register(string moduleId, string actionId, HotkeyGesture gesture, Action callback);

    /// <summary>
    /// Unregisters a previously registered hotkey for a specific module action.
    /// </summary>
    /// <param name="moduleId">The owning module identifier.</param>
    /// <param name="actionId">The action identifier within the module.</param>
    /// <returns><see langword="true"/> if a registration was found and removed; otherwise <see langword="false"/>.</returns>
    bool Unregister(string moduleId, string actionId);

    /// <summary>
    /// Unregisters all hotkeys owned by the specified module.
    /// </summary>
    /// <param name="moduleId">The owning module identifier.</param>
    /// <returns>The number of hotkeys removed.</returns>
    int UnregisterModule(string moduleId);

    /// <summary>
    /// Checks whether a gesture conflicts with existing module or system hotkeys without keeping it registered.
    /// </summary>
    /// <param name="moduleId">The requesting module identifier.</param>
    /// <param name="actionId">The requesting action identifier.</param>
    /// <param name="gesture">The gesture to validate.</param>
    /// <returns>A result describing whether the gesture is available.</returns>
    HotkeyRegistrationResult CheckConflict(string moduleId, string actionId, HotkeyGesture gesture);

    /// <summary>
    /// Returns a snapshot of all currently registered hotkeys.
    /// </summary>
    IReadOnlyList<HotkeyRegistrationInfo> GetRegisteredHotkeys();
}
