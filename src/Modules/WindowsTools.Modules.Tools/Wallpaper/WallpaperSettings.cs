using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Persisted wallpaper switcher settings.
/// </summary>
public sealed class WallpaperSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// User-selected folder scanned for wallpaper images.
    /// </summary>
    public string? FolderPath { get; set; }
}