namespace WindowsTools.Modules.Tools.KeepAwake;

/// <summary>
/// Supported duration presets for keep-awake mode.
/// </summary>
public enum KeepAwakeDuration
{
    /// <summary>
    /// Keep awake until manually disabled or application exit.
    /// </summary>
    Indefinite = 0,

    /// <summary>
    /// Keep awake for 30 minutes.
    /// </summary>
    ThirtyMinutes = 1,

    /// <summary>
    /// Keep awake for 1 hour.
    /// </summary>
    OneHour = 2,

    /// <summary>
    /// Keep awake for 2 hours.
    /// </summary>
    TwoHours = 3
}

/// <summary>
/// Persisted settings for the Keep Awake tool under the <c>tools.keep-awake</c> section.
/// </summary>
public sealed class KeepAwakeSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets whether keep-awake is enabled.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Gets or sets whether the display should also be prevented from turning off.
    /// </summary>
    public bool KeepDisplayOn { get; set; }

    /// <summary>
    /// Gets or sets the selected duration preset.
    /// </summary>
    public KeepAwakeDuration Duration { get; set; } = KeepAwakeDuration.Indefinite;

    /// <summary>
    /// Gets or sets the optional global hotkey gesture for toggling keep-awake.
    /// </summary>
    public string? HotkeyGesture { get; set; } = "Ctrl+Alt+K";
}
