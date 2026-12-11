using WindowsTools.Modules.Capture.Screenshot;

namespace WindowsTools.Modules.Capture.Tests;

public sealed class ScreenshotControllerTests
{
    private sealed class FakeScreenshotService : IScreenshotService
    {
        public ScreenshotMode? LastMode { get; private set; }

        public Task<ScreenshotResult> CaptureAsync(
            ScreenshotMode mode,
            string outputDirectory,
            CancellationToken ct = default)
        {
            LastMode = mode;
            return Task.FromResult(new ScreenshotResult(true, Path.Combine(outputDirectory, "shot.png")));
        }
    }

    [Fact]
    public async Task CaptureAsync_ForwardsModeAndOutputDirectory()
    {
        var service = new FakeScreenshotService();
        var controller = new ScreenshotController(service)
        {
            OutputDirectory = @"C:\Temp\Shots"
        };

        var result = await controller.CaptureAsync(ScreenshotMode.Region);
        Assert.True(result.Success);
        Assert.Equal(ScreenshotMode.Region, service.LastMode);
        Assert.Equal(@"C:\Temp\Shots\shot.png", result.FilePath);
    }
}
