using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Default <see cref="IWallpaperService"/> using folder scan and <see cref="IDesktopWallpaperInterop"/>.
/// </summary>
public sealed class SystemWallpaperService : IWallpaperService
{
    private const int MaxWallpapers = 500;

    private readonly IDesktopWallpaperInterop _desktopWallpaper;

    /// <summary>
    /// Initializes a new instance of <see cref="SystemWallpaperService"/>.
    /// </summary>
    public SystemWallpaperService(IDesktopWallpaperInterop desktopWallpaper)
    {
        ArgumentNullException.ThrowIfNull(desktopWallpaper);
        _desktopWallpaper = desktopWallpaper;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<WallpaperEntry>> ScanFolderAsync(string folderPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        return Task.Run<IReadOnlyList<WallpaperEntry>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(folderPath))
            {
                return Array.Empty<WallpaperEntry>();
            }

            var results = new List<WallpaperEntry>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!WallpaperController.IsSupportedImage(file))
                    {
                        continue;
                    }

                    results.Add(new WallpaperEntry(Path.GetFileNameWithoutExtension(file), file));
                    if (results.Count >= MaxWallpapers)
                    {
                        break;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
            }

            return results;
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_desktopWallpaper.TrySetWallpaper(filePath));
    }
}
