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
    /// Lists supported images under <paramref name="folderPath"/> (scanned asynchronously).
    /// </summary>
    Task<IReadOnlyList<WallpaperEntry>> ScanFolderAsync(string folderPath, CancellationToken ct = default);

    /// <summary>
    /// Applies the specified image file as the desktop wallpaper.
    /// </summary>
    Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default);
}