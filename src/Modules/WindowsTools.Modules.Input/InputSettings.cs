namespace WindowsTools.Modules.Input;

/// <summary>
/// Persisted settings of the Input module.
/// </summary>
public sealed class InputSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets a value indicating whether focus follows the window under the mouse.
    /// </summary>
    public bool FocusFollowsMouse { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether pointer acceleration is turned off while the module runs.
    /// </summary>
    public bool DisablePointerAcceleration { get; set; }
}
