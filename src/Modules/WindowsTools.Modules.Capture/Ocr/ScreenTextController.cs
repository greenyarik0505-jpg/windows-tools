namespace WindowsTools.Modules.Capture.Ocr;

/// <summary>
/// Result of an OCR or QR/barcode recognition pass.
/// </summary>
public sealed record ScreenTextResult(string? ExtractedText, IReadOnlyList<string> QrPayloads);

/// <summary>
/// Abstracts OCR and QR code recognition from an image buffer.
/// </summary>
public interface IScreenTextRecognizer
{
    /// <summary>
    /// Extracts text and QR payloads from an image file.
    /// </summary>
    Task<ScreenTextResult> RecognizeAsync(string imagePath, CancellationToken ct = default);
}

/// <summary>
/// Coordinates screen text (OCR) and QR code extraction.
/// </summary>
public sealed class ScreenTextController
{
    private readonly IScreenTextRecognizer _recognizer;

    /// <summary>
    /// Initializes a new instance of <see cref="ScreenTextController"/>.
    /// </summary>
    public ScreenTextController(IScreenTextRecognizer recognizer)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        _recognizer = recognizer;
    }

    /// <summary>
    /// Recognizes text and QR codes from the specified image.
    /// </summary>
    public Task<ScreenTextResult> RecognizeAsync(string imagePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return _recognizer.RecognizeAsync(imagePath, ct);
    }
}
