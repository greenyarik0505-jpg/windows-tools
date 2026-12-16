namespace WindowsTools.Modules.Capture.Media;

/// <summary>
/// Target output format for media compression.
/// </summary>
public enum MediaCompressionFormat
{
    /// <summary>H.264/H.265 MP4 video output.</summary>
    Mp4,

    /// <summary>WebP image or animated sequence output.</summary>
    WebP,

    /// <summary>Lossless PNG image output.</summary>
    Png,

    /// <summary>Animated GIF loop output.</summary>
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
