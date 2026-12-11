namespace WindowsTools.Modules.Capture.Media;

/// <summary>
/// Target output format for media compression.
/// </summary>
public enum MediaCompressionFormat
{
    Mp4,
    WebP,
    Png,
    Gif
}

/// <summary>
/// Coordinates media compression presets and validation.
/// </summary>
public sealed class MediaCompressionController
{
    /// <summary>
    /// Clamps quality percentage to [1, 100].
    /// </summary>
    public static int NormalizeQuality(int qualityPercent) => Math.Clamp(qualityPercent, 1, 100);
}
