using Windows.Globalization;
using Windows.Media.Ocr;

namespace WindowsTools.Modules.Capture.Ocr;

/// <summary>
/// Result of checking local Windows OCR language pack availability.
/// </summary>
public sealed record OcrAvailabilityResult(bool IsSupported, string LanguageTag);

/// <summary>
/// Provides 100% local OCR capability checks using <see cref="OcrEngine"/>.
/// </summary>
public static class ScreenOcrService
{
    /// <summary>
    /// Checks whether the local Windows OCR engine supports the given BCP-47 language tag (e.g. <c>uk-UA</c> or <c>en-US</c>).
    /// </summary>
    public static OcrAvailabilityResult CheckLanguageSupport(string languageTag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(languageTag);

        try
        {
            var language = new Language(languageTag);
            var supported = OcrEngine.IsLanguageSupported(language);
            return new OcrAvailabilityResult(supported, languageTag);
        }
        catch (Exception)
        {
            return new OcrAvailabilityResult(false, languageTag);
        }
    }
}
