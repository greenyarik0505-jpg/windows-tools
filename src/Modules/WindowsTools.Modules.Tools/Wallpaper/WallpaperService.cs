using Microsoft.Win32;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Supported wallpaper fill modes on Windows.
/// </summary>
public enum WallpaperFillMode
{
    /// <summary>Fill the monitor while preserving aspect ratio.</summary>
    Fill = 0,

    /// <summary>Fit the entire image within the monitor.</summary>
    Fit = 1,

    /// <summary>Stretch the image to fill the monitor.</summary>
    Stretch = 2,

    /// <summary>Tile the image across the monitor.</summary>
    Tile = 3,

    /// <summary>Center the image without scaling.</summary>
    Center = 4,

    /// <summary>Span a single image across all monitors.</summary>
    Span = 5
}

/// <summary>
/// Represents an image file candidate in a wallpaper folder.
/// </summary>
public sealed record WallpaperCandidate(string FilePath, string FileName, long SizeBytes);

/// <summary>
/// Enumerates wallpaper images and applies fill mode settings.
/// </summary>
public sealed class WallpaperService
{
    private static readonly HashSet<string> _supportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp"
    };

    /// <summary>
    /// Lists supported image files in the given folder for previewing.
    /// </summary>
    public static IReadOnlyList<WallpaperCandidate> GetCandidates(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return [];
        }

        return Directory.EnumerateFiles(folderPath)
            .Where(path => _supportedExtensions.Contains(Path.GetExtension(path)))
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new WallpaperCandidate(path, info.Name, info.Length);
            })
            .OrderBy(static c => c.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Updates the desktop wallpaper fill mode in the Windows registry.
    /// </summary>
    public static void ApplyFillMode(WallpaperFillMode mode)
    {
        var (style, tile) = mode switch
        {
            WallpaperFillMode.Fill => ("10", "0"),
            WallpaperFillMode.Fit => ("6", "0"),
            WallpaperFillMode.Stretch => ("2", "0"),
            WallpaperFillMode.Tile => ("0", "1"),
            WallpaperFillMode.Span => ("22", "0"),
            _ => ("0", "0")
        };

        using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop", writable: true);
        key?.SetValue("WallpaperStyle", style, RegistryValueKind.String);
        key?.SetValue("TileWallpaper", tile, RegistryValueKind.String);
    }
}
