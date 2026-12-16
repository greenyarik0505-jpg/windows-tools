using WindowsTools.Modules.Tools.Wallpaper;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class WallpaperControllerTests
{
    private sealed class FakeWallpaperService : IWallpaperService
    {
        public string? LastAppliedPath { get; private set; }

        public Task<IReadOnlyList<WallpaperEntry>> GetWallpapersAsync(string? folderPath = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WallpaperEntry>>(
            [
                new WallpaperEntry("Mountain", @"C:\Wallpapers\Mountain.jpg"),
                new WallpaperEntry("Ocean", @"C:\Wallpapers\Ocean.png")
            ]);

        public Task<bool> SetWallpaperAsync(string filePath, CancellationToken ct = default)
        {
            LastAppliedPath = filePath;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void IsSupportedImageValidatesExtensions()
    {
        Assert.True(WallpaperController.IsSupportedImage("photo.jpg"));
        Assert.True(WallpaperController.IsSupportedImage("photo.PNG"));
        Assert.False(WallpaperController.IsSupportedImage("notes.txt"));
        Assert.False(WallpaperController.IsSupportedImage(string.Empty));
    }

    [Fact]
    public async Task GetWallpapersAsyncFiltersByQuery()
    {
        var controller = new WallpaperController(new FakeWallpaperService());
        var filtered = await controller.GetWallpapersAsync(query: "mount");

        Assert.Single(filtered);
        Assert.Equal("Mountain", filtered[0].Name);
    }

    [Fact]
    public async Task ApplyAsyncCallsServiceForSupportedImage()
    {
        var service = new FakeWallpaperService();
        var controller = new WallpaperController(service);

        var ok = await controller.ApplyAsync(new WallpaperEntry("Ocean", @"C:\Wallpapers\Ocean.png"));
        Assert.True(ok);
        Assert.Equal(@"C:\Wallpapers\Ocean.png", service.LastAppliedPath);
    }
}
