namespace WindowsTools.Core.Modules;

/// <summary>
/// Optional interface for an <see cref="IModule"/> that has its own settings page.
/// The settings window shows the content under the module's card on the "Modules" page.
/// </summary>
/// <remarks>
/// Core does not reference WinUI, so the content is returned as <see cref="object"/>; the shell expects a
/// <c>Microsoft.UI.Xaml.UIElement</c>. The factory is called on the UI thread, only while the module is running,
/// and again each time the settings window rebuilds the list (for example after a language change), so it must
/// return a new element every call and read current values from the module's own settings.
/// </remarks>
public interface IModuleSettingsProvider
{
    /// <summary>
    /// Creates the module's settings UI.
    /// </summary>
    /// <returns>A new WinUI <c>UIElement</c>.</returns>
    object CreateSettingsContent();
}
