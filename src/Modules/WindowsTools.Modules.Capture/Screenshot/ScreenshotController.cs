namespace WindowsTools.Modules.Capture.Screenshot;

/// <summary>
/// Supported screenshot capture modes.
/// </summary>
public enum ScreenshotMode
{
    Region,
    Window,
    FullScreen
}

/// <summary>
/// Result of a screenshot capture operation.
/// </summary>
public sealed record ScreenshotResult(bool Success, string? FilePath = null, string? ErrorMessage = null);

/// <summary>
/// Abstracts capturing screenshots to disk or clipboard.
/// </summary>
public interface IScreenshotService
{
    /// <summary>
    /// Captures a screenshot using the specified mode and saves it to <paramref name="outputDirectory"/>.
    /// </summary>
    Task<ScreenshotResult> CaptureAsync(ScreenshotMode mode, string outputDirectory, CancellationToken ct = default);
}

/// <summary>
/// Coordinates screenshot capture modes and output path generation.
/// </summary>
public sealed class ScreenshotController
{
    private readonly IScreenshotService _screenshotService;

    /// <summary>
    /// Initializes a new instance of <see cref="ScreenshotController"/>.
    /// </summary>
    public ScreenshotController(IScreenshotService screenshotService)
    {
        ArgumentNullException.ThrowIfNull(screenshotService);
        _screenshotService = screenshotService;
    }

    /// <summary>
    /// Default directory for saved screenshots.
    /// </summary>
    public string OutputDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "Screenshots");

    /// <summary>
    /// Captures a screenshot in the requested mode.
    /// </summary>
    public Task<ScreenshotResult> CaptureAsync(ScreenshotMode mode, CancellationToken ct = default) =>
        _screenshotService.CaptureAsync(mode, OutputDirectory, ct);
}
