using Windows.Storage;
using Windows.System.UserProfile;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Default <see cref="IWallpaperService"/> using Windows personalization APIs.
/// </summary>
public sealed class SystemWallpaperService : IWallpaperService
{
    /// <inheritdoc />
    public Task<IReadOnlyList<WallpaperEntry>> GetWallpapersAsync(string? folderPath = null, CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<WallpaperEntry>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var folders = new List<string>();
            if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
            {
                folders.Add(folderPath);
            }
            else
            {
                var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (!string.IsNullOrWhiteSpace(pictures) && Directory.Exists(pictures))
                {
                    folders.Add(pictures);
                }

                var windowsWallpapers = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "Web",
                    "Wallpaper");
                if (Directory.Exists(windowsWallpapers))
                {
                    folders.Add(windowsWallpapers);
                }
            }

            var results = new List<WallpaperEntry>();
            foreach (var dir in folders)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                    {
                        if (WallpaperController.IsSupportedImage(file))
                        {
                            results.Add(new WallpaperEntry(Path.GetFileNameWithoutExtension(file), file));
                        }

                        if (results.Count >= 100)
                        {
                            return results;
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Skip inaccessible folders.
                }
                catch (IOException)
                {
                    // Skip transient IO errors.
                }
            }

            return results;
        }, ct);
    }

    /// <inheritdoc />
    public async Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || !UserProfilePersonalizationSettings.IsSupported())
        {
            return false;
        }

        ct.ThrowIfCancellationRequested();
        var file = await StorageFile.GetFileFromPathAsync(filePath);
        return await UserProfilePersonalizationSettings.Current.TrySetWallpaperImageAsync(file);
    }
}
