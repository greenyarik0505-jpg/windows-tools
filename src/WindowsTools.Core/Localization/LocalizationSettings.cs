using WindowsTools.Core.Settings;

namespace WindowsTools.Core.Localization;

/// <summary>
/// Supported UI language preferences for WindowsTools.
/// </summary>
public enum AppLanguage
{
    /// <summary>
    /// Follow the operating system display language, falling back to English when unsupported.
    /// </summary>
    System = 0,

    /// <summary>
    /// Force Ukrainian (<c>uk-UA</c>).
    /// </summary>
    UkUa = 1,

    /// <summary>
    /// Force English (<c>en-US</c>).
    /// </summary>
    EnUs = 2
}

/// <summary>
/// Persisted localization settings stored under the <c>localization</c> settings section.
/// </summary>
public sealed class LocalizationSettings : IVersionedSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets the selected UI language preference.
    /// </summary>
    public AppLanguage Language { get; set; } = AppLanguage.System;
}
