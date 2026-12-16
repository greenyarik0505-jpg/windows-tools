using WindowsTools.Modules.Capture.Screenshot;
using Xunit;

namespace WindowsTools.Modules.Capture.Tests;

/// <summary>Tests screenshot capture forwarding for mode and output directory.</summary>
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

    /// <summary>Verifies CaptureAsync forwards the capture mode and configured output directory.</summary>
    [Fact]
    public async Task CaptureAsyncForwardsModeAndOutputDirectory()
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
