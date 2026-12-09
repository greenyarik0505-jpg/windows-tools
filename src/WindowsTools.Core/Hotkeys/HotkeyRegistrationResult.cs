namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Categorizes why a global hotkey registration or validation failed.
/// </summary>
public enum HotkeyConflictKind
{
    /// <summary>
    /// No conflict; the hotkey is available or registered.
    /// </summary>
    None = 0,

    /// <summary>
    /// The gesture is already registered by another module or action in WindowsTools.
    /// </summary>
    ModuleConflict = 1,

    /// <summary>
    /// The gesture is already reserved by Windows or another running application.
    /// </summary>
    SystemConflict = 2,

    /// <summary>
    /// The gesture is empty or otherwise invalid.
    /// </summary>
    InvalidGesture = 3,
}

/// <summary>
/// Represents the outcome of registering or validating a global hotkey.
/// </summary>
/// <param name="Success">Whether the operation succeeded.</param>
/// <param name="ConflictKind">The type of conflict, if any.</param>
/// <param name="ConflictingModuleId">The module identifier holding the conflicting hotkey, if applicable.</param>
/// <param name="ErrorMessage">A human-readable error message when <paramref name="Success"/> is <see langword="false"/>.</param>
public sealed record HotkeyRegistrationResult(
    bool Success,
    HotkeyConflictKind ConflictKind,
    string? ConflictingModuleId,
    string? ErrorMessage)
{
    /// <summary>
    /// Creates a successful registration result.
    /// </summary>
    public static HotkeyRegistrationResult Ok() =>
        new(true, HotkeyConflictKind.None, null, null);

    /// <summary>
    /// Creates a failure result indicating a conflict with another registered module hotkey.
    /// </summary>
    public static HotkeyRegistrationResult ModuleConflict(string conflictingModuleId, HotkeyGesture gesture) =>
        new(
            false,
            HotkeyConflictKind.ModuleConflict,
            conflictingModuleId,
            $"Hotkey '{gesture}' is already registered by module '{conflictingModuleId}'.");

    /// <summary>
    /// Creates a failure result indicating a conflict with Windows or another application.
    /// </summary>
    public static HotkeyRegistrationResult SystemConflict(HotkeyGesture gesture) =>
        new(
            false,
            HotkeyConflictKind.SystemConflict,
            null,
            $"Hotkey '{gesture}' is already in use by Windows or another application.");

    /// <summary>
    /// Creates a failure result indicating an invalid hotkey gesture.
    /// </summary>
    public static HotkeyRegistrationResult Invalid(string message) =>
        new(false, HotkeyConflictKind.InvalidGesture, null, message);
}

/// <summary>
/// Describes a currently registered global hotkey.
/// </summary>
/// <param name="ModuleId">The owning module identifier.</param>
/// <param name="ActionId">The action identifier within the module.</param>
/// <param name="Gesture">The registered hotkey gesture.</param>
public sealed record HotkeyRegistrationInfo(
    string ModuleId,
    string ActionId,
    HotkeyGesture Gesture);
