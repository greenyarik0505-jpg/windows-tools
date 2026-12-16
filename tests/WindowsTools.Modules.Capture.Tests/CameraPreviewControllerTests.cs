using WindowsTools.Modules.Capture.Camera;
using Xunit;

namespace WindowsTools.Modules.Capture.Tests;

/// <summary>Tests camera preview device discovery and active preview state.</summary>
public sealed class CameraPreviewControllerTests
{
    private sealed class FakeCameraDeviceProvider : ICameraDeviceProvider
    {
        public Task<IReadOnlyList<CameraDeviceInfo>> GetDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CameraDeviceInfo>>(
            [
                new CameraDeviceInfo("cam-1", "Integrated Camera")
            ]);
    }

    /// <summary>Verifies StartPreview and StopPreview update preview state and selected device.</summary>
    [Fact]
    public async Task StartAndStopPreviewUpdatesState()
    {
        var controller = new CameraPreviewController(new FakeCameraDeviceProvider());
        var devices = await controller.GetDevicesAsync();
        Assert.Single(devices);

        controller.StartPreview(devices[0].Id);
        Assert.True(controller.IsPreviewActive);
        Assert.Equal("cam-1", controller.SelectedDeviceId);

        controller.StopPreview();
        Assert.False(controller.IsPreviewActive);
    }
}
