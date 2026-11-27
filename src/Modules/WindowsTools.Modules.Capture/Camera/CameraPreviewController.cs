namespace WindowsTools.Modules.Capture.Camera;

/// <summary>
/// Mirror frame shape for the floating camera preview.
/// </summary>
public enum CameraPreviewShape
{
    /// <summary>Rectangular frame.</summary>
    Rectangle = 0,

    /// <summary>Circular frame.</summary>
    Circle = 1
}

/// <summary>
/// Manages camera preview session state and guarantees immediate device release on close.
/// </summary>
public sealed class CameraPreviewController : IDisposable
{
    private IDisposable? _activeDeviceLease;

    /// <summary>
    /// Gets whether a camera device is currently active.
    /// </summary>
    public bool IsActive => _activeDeviceLease is not null;

    /// <summary>
    /// Gets or sets the selected camera device identifier.
    /// </summary>
    public string? SelectedDeviceId { get; set; }

    /// <summary>
    /// Gets or sets the preview window shape.
    /// </summary>
    public CameraPreviewShape Shape { get; set; } = CameraPreviewShape.Circle;

    /// <summary>
    /// Gets or sets whether the preview window stays always on top.
    /// </summary>
    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>
    /// Attaches an active camera capture lease.
    /// </summary>
    public void StartPreview(string deviceId, IDisposable deviceLease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentNullException.ThrowIfNull(deviceLease);

        CloseAndRelease();
        SelectedDeviceId = deviceId;
        _activeDeviceLease = deviceLease;
    }

    /// <summary>
    /// Immediately disposes the active camera lease so the hardware LED turns off on window close.
    /// </summary>
    public void CloseAndRelease()
    {
        _activeDeviceLease?.Dispose();
        _activeDeviceLease = null;
    }

    /// <inheritdoc />
    public void Dispose() => CloseAndRelease();
}
