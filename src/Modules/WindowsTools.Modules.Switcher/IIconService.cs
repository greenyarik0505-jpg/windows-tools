namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Provides process icons for the window switcher.
/// Icons are cached by process name so repeated lookups are fast.
/// </summary>
public interface IIconService
{
    /// <summary>
    /// Gets the small icon for the given process name, or <see langword="null"/> if no icon could be loaded.
    /// </summary>
    /// <param name="processName">The process name (e.g. "devenv", "Code").</param>
    byte[]? GetProcessIcon(string processName);
}
