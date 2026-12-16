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

    /// <summary>
    /// Gets or sets a value indicating whether Alt+F4, Ctrl+W and Ctrl+Q need a second press.
    /// </summary>
    public bool CloseProtection { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether switch chatter on worn keys and buttons is filtered.
    /// </summary>
    public bool Debounce { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether typed snippet triggers are expanded.
    /// </summary>
    public bool Snippets { get; set; }

    /// <summary>
    /// Gets or sets the snippet list, one <c>trigger=expansion</c> per line.
    /// </summary>
    public string SnippetLines { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether wheel steps are split into smooth sub-steps.
    /// </summary>
    public bool SmoothScroll { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Caps Lock acts as a Ctrl+Alt+Shift modifier.
    /// </summary>
    public bool SuperKey { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether vertical scrolling is inverted.
    /// </summary>
    public bool InvertScroll { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Shift turns the wheel into horizontal scrolling.
    /// </summary>
    public bool HorizontalWithShift { get; set; }

    /// <summary>
    /// Gets or sets the chord sent by the back thumb button, or an empty string for its native action.
    /// </summary>
    public string MouseBack { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the chord sent by the forward thumb button, or an empty string for its native action.
    /// </summary>
    public string MouseForward { get; set; } = string.Empty;
}
