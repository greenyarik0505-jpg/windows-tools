namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Coordinates wallpaper discovery, filtering, and selection with in-memory caching.
/// </summary>
public sealed class WallpaperController
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp"
    };

    private readonly IWallpaperService _wallpaperService;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    private string? _cachedFolder;
    private bool _cacheLoaded;
    private IReadOnlyList<WallpaperEntry> _cachedEntries = [];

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
        return SupportedExtensions.Contains(ext);
    }

    /// <summary>
    /// Ensures wallpapers from <paramref name="folderPath"/> are loaded into the cache (async scan once per folder).
    /// </summary>
    public async Task RefreshCacheAsync(string? folderPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            _cachedFolder = null;
            _cacheLoaded = false;
            _cachedEntries = [];
            return;
        }

        var normalized = Path.GetFullPath(folderPath);
        if (string.Equals(_cachedFolder, normalized, StringComparison.OrdinalIgnoreCase) && _cacheLoaded)
        {
            return;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (string.Equals(_cachedFolder, normalized, StringComparison.OrdinalIgnoreCase) && _cacheLoaded)
            {
                return;
            }

            _cachedEntries = await _wallpaperService.ScanFolderAsync(normalized, ct).ConfigureAwait(false);
            _cachedFolder = normalized;
            _cacheLoaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>
    /// Filters the cached wallpaper list by name (in-memory only; does not touch disk).
    /// </summary>
    public IReadOnlyList<WallpaperEntry> FilterCached(string? query, int maxResults = 20)
    {
        if (_cachedEntries.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return _cachedEntries.Take(maxResults).ToList();
        }

        var trimmed = query.Trim();
        return _cachedEntries
            .Where(w => w.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .Take(maxResults)
            .ToList();
    }

    /// <summary>
    /// Drops the scan cache so the next refresh rescans disk.
    /// </summary>
    public void InvalidateCache()
    {
        _cachedFolder = null;
        _cacheLoaded = false;
        _cachedEntries = [];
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