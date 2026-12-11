using Windows.Devices.Enumeration;

namespace WindowsTools.Modules.Capture.Camera;

/// <summary>
/// Default <see cref="ICameraDeviceProvider"/> using <see cref="DeviceInformation"/>.
/// </summary>
public sealed class WindowsCameraDeviceProvider : ICameraDeviceProvider
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CameraDeviceInfo>> GetDevicesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices
            .Select(d => new CameraDeviceInfo(d.Id, d.Name))
            .ToList();
    }
}
