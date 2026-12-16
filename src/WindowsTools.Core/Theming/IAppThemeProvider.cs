namespace WindowsTools.Core.Theming;

/// <summary>
/// Exposes the effective application light/dark theme to independent modules without UI dependencies.
/// </summary>
public interface IAppThemeProvider
{
    /// <summary>
    /// Gets a value indicating whether dark mode is currently active.
    /// </summary>
    bool IsDarkTheme { get; }

    /// <summary>
    /// Occurs when the effective light or dark mode changes.
    /// </summary>
    event EventHandler? ThemeChanged;
}
