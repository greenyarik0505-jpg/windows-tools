namespace WindowsTools.Core.Localization;

/// <summary>
/// Provides localized string lookups for a specific module or application scope.
/// </summary>
public interface IStringResourceProvider
{
    /// <summary>
    /// Gets the unique scope name (for example, <c>app</c> or <c>tools</c>).
    /// </summary>
    string Scope { get; }

    /// <summary>
    /// Attempts to resolve a localized string for the specified key and culture.
    /// </summary>
    /// <param name="key">Resource key.</param>
    /// <param name="cultureName">BCP-47 culture name (such as <c>uk-UA</c> or <c>en-US</c>).</param>
    /// <returns>The localized value, or <c>null</c> if not found.</returns>
    string? TryGetString(string key, string cultureName);
}
