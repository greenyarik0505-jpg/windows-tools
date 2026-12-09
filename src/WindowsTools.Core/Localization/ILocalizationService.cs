namespace WindowsTools.Core.Localization;

/// <summary>
/// Resolves localized strings for the application and modules with fallback to <c>en-US</c>.
/// </summary>
public interface ILocalizationService
{
    /// <summary>
    /// Occurs when the active language preference changes.
    /// </summary>
    event EventHandler? LanguageChanged;

    /// <summary>
    /// Gets the configured language preference.
    /// </summary>
    AppLanguage CurrentLanguage { get; }

    /// <summary>
    /// Gets the effective BCP-47 culture name (<c>uk-UA</c> or <c>en-US</c>).
    /// </summary>
    string EffectiveCultureName { get; }

    /// <summary>
    /// Loads persisted language settings.
    /// </summary>
    Task InitializeAsync(CancellationToken ct = default);

    /// <summary>
    /// Updates and persists the UI language preference.
    /// </summary>
    Task SetLanguageAsync(AppLanguage language, CancellationToken ct = default);

    /// <summary>
    /// Registers a string resource provider for a module or application scope.
    /// </summary>
    void RegisterProvider(IStringResourceProvider provider);

    /// <summary>
    /// Resolves a localized string for the specified scope and key, falling back to <c>en-US</c>.
    /// </summary>
    string GetString(string scope, string key, params object[] args);
}
