using WindowsTools.Core.Settings;

namespace WindowsTools.Core.Updates;

/// <summary>
/// Persisted update check preferences stored under the <c>updates</c> settings section.
/// </summary>
public sealed class UpdateSettings : IVersionedSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets whether the application checks GitHub Releases automatically on launch.
    /// </summary>
    public bool AutoCheckEnabled { get; set; } = true;
}
