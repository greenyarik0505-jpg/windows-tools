namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Coordinates wallpaper discovery, filtering, and selection.
/// </summary>
public sealed class WallpaperController
{
    private static readonly HashSet<string> _supportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp"
    };

    private readonly IWallpaperService _wallpaperService;

    /// <summary>
    /// Initializes a new instance of <see cref="WallpaperController"/>.
    /// </summary>
    public WallpaperController(IWallpaperService wallpaperService)
    {
        ArgumentNullException.ThrowIfNull(wallpaperService);
        _wallpaperService = wallpaperService;
    }

    /// <summary>
    /// Returns true when the file extension is a supported wallpaper image format.
    /// </summary>
    public static bool IsSupportedImage(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var ext = Path.GetExtension(filePath);
        return _supportedExtensions.Contains(ext);
    }

    /// <summary>
    /// Loads available wallpapers, optionally filtered by name.
    /// </summary>
    public async Task<IReadOnlyList<WallpaperEntry>> GetWallpapersAsync(
        string? folderPath = null,
        string? query = null,
        CancellationToken ct = default)
    {
        var all = await _wallpaperService.GetWallpapersAsync(folderPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(query))
        {
            return all;
        }

        var trimmed = query.Trim();
        return all
            .Where(w => w.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// Applies the selected wallpaper.
    /// </summary>
    public Task<bool> ApplyAsync(WallpaperEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return IsSupportedImage(entry.FilePath)
            ? _wallpaperService.SetWallpaperAsync(entry.FilePath, ct)
            : Task.FromResult(false);
    }
}
