namespace WindowsTools.Modules.Capture.Camera;

/// <summary>
/// Represents a video capture device.
/// </summary>
public sealed record CameraDeviceInfo(string Id, string Name);

/// <summary>
/// Abstracts enumerating available camera devices.
/// </summary>
public interface ICameraDeviceProvider
{
    /// <summary>
    /// Returns available video capture devices.
    /// </summary>
    Task<IReadOnlyList<CameraDeviceInfo>> GetDevicesAsync(CancellationToken ct = default);
}

/// <summary>
/// Coordinates camera preview selection, mirror mode, and lifecycle.
/// </summary>
public sealed class CameraPreviewController
{
    private readonly ICameraDeviceProvider _deviceProvider;

    /// <summary>
    /// Initializes a new instance of <see cref="CameraPreviewController"/>.
    /// </summary>
    public CameraPreviewController(ICameraDeviceProvider deviceProvider)
    {
        ArgumentNullException.ThrowIfNull(deviceProvider);
        _deviceProvider = deviceProvider;
    }

    /// <summary>
    /// Whether the camera preview is currently active.
    /// </summary>
    public bool IsPreviewActive { get; private set; }

    /// <summary>
    /// Whether the preview image is horizontally mirrored.
    /// </summary>
    public bool IsMirrored { get; set; } = true;

    /// <summary>
    /// Currently selected camera device identifier.
    /// </summary>
    public string? SelectedDeviceId { get; private set; }

    /// <summary>
    /// Lists available camera devices.
    /// </summary>
    public Task<IReadOnlyList<CameraDeviceInfo>> GetDevicesAsync(CancellationToken ct = default) =>
        _deviceProvider.GetDevicesAsync(ct);

    /// <summary>
    /// Starts the camera preview for the specified device.
    /// </summary>
    public void StartPreview(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        SelectedDeviceId = deviceId;
        IsPreviewActive = true;
    }

    /// <summary>
    /// Stops the camera preview and releases active state.
    /// </summary>
    public void StopPreview()
    {
        IsPreviewActive = false;
    }
}
