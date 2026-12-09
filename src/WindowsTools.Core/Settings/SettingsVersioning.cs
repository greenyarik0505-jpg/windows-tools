using System.Text.Json.Nodes;

namespace WindowsTools.Core.Settings;

/// <summary>
/// Implemented by settings models whose JSON layout can change between releases.
/// </summary>
/// <remarks>
/// The default instance passed to <see cref="ISettingsStore.LoadAsync{T}"/> carries the current version; files
/// written by older releases carry a lower <c>SchemaVersion</c> and are upgraded by <see cref="ISettingsMigration"/>
/// steps before they are deserialized. A file without <c>SchemaVersion</c> is treated as version 1.
/// </remarks>
public interface IVersionedSettings
{
    /// <summary>
    /// Gets or sets the schema version of this settings payload. Serialized as <c>SchemaVersion</c>.
    /// </summary>
    int SchemaVersion { get; set; }
}

/// <summary>
/// One upgrade step for a settings section: turns the JSON written with <see cref="FromVersion"/> into
/// the layout of <see cref="FromVersion"/> + 1. Register implementations in DI.
/// </summary>
public interface ISettingsMigration
{
    /// <summary>
    /// Gets the settings section this step applies to, for example <c>modules</c>.
    /// </summary>
    string SectionId { get; }

    /// <summary>
    /// Gets the schema version this step upgrades from.
    /// </summary>
    int FromVersion { get; }

    /// <summary>
    /// Rewrites <paramref name="section"/> in place. The store sets <c>SchemaVersion</c> afterwards.
    /// </summary>
    /// <param name="section">The section JSON as written by the older release.</param>
    void Migrate(JsonObject section);
}
