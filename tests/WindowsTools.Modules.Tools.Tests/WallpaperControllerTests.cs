using WindowsTools.Modules.Tools.Wallpaper;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class WallpaperControllerTests
{
    private sealed class FakeWallpaperService : IWallpaperService
    {
        public string? LastScannedFolder { get; private set; }

        public string? LastAppliedPath { get; private set; }

        public Task<IReadOnlyList<WallpaperEntry>> ScanFolderAsync(string folderPath, CancellationToken ct = default)
        {
            LastScannedFolder = folderPath;
            return Task.FromResult<IReadOnlyList<WallpaperEntry>>(
            [
                new WallpaperEntry("Mountain", Path.Combine(folderPath, "Mountain.jpg")),
                new WallpaperEntry("Ocean", Path.Combine(folderPath, "Ocean.png"))
            ]);
        }

        public Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default)
        {
            LastAppliedPath = filePath;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void IsSupportedImage_ValidatesExtensions()
    {
        Assert.True(WallpaperController.IsSupportedImage("photo.jpg"));
        Assert.True(WallpaperController.IsSupportedImage("photo.PNG"));
        Assert.False(WallpaperController.IsSupportedImage("notes.txt"));
        Assert.False(WallpaperController.IsSupportedImage(string.Empty));
    }

    [Fact]
    public async Task FilterCached_FiltersInMemoryWithoutRescanning()
    {
        var service = new FakeWallpaperService();
        var controller = new WallpaperController(service);
        await controller.RefreshCacheAsync(@"C:\Wallpapers");

        var filtered = controller.FilterCached("mount");
        Assert.Single(filtered);
        Assert.Equal("Mountain", filtered[0].Name);

        _ = controller.FilterCached("ocean");
        Assert.Equal(@"C:\Wallpapers", service.LastScannedFolder);
    }

    [Fact]
    public async Task ApplyAsync_CallsServiceForSupportedImage()
    {
        var service = new FakeWallpaperService();
        var controller = new WallpaperController(service);

        var ok = await controller.ApplyAsync(new WallpaperEntry("Ocean", @"C:\Wallpapers\Ocean.png"));
        Assert.True(ok);
        Assert.Equal(@"C:\Wallpapers\Ocean.png", service.LastAppliedPath);
    }
}