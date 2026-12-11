namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Represents a wallpaper image file.
/// </summary>
public sealed record WallpaperEntry(string Name, string FilePath);

/// <summary>
/// Abstracts reading and applying desktop wallpapers.
/// </summary>
public interface IWallpaperService
{
    /// <summary>
    /// Lists available wallpaper images from the configured or default folders.
    /// </summary>
    Task<IReadOnlyList<WallpaperEntry>> GetWallpapersAsync(string? folderPath = null, CancellationToken ct = default);

    /// <summary>
    /// Applies the specified image file as the desktop wallpaper.
    /// </summary>
    Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default);
}
