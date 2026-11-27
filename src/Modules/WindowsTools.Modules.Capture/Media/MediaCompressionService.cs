namespace WindowsTools.Modules.Capture.Media;

/// <summary>
/// Compression quality preset.
/// </summary>
public enum CompressionQuality
{
    /// <summary>Smallest file size.</summary>
    Low = 0,

    /// <summary>Balanced size and visual quality.</summary>
    Medium = 1,

    /// <summary>High visual quality.</summary>
    High = 2
}

/// <summary>
/// Reports original and compressed file sizes after media compression.
/// </summary>
public sealed record CompressionResult(
    string OutputPath,
    long OriginalBytes,
    long CompressedBytes);

/// <summary>
/// Resolves non-destructive output paths and size savings for media compression.
/// </summary>
public static class MediaCompressionService
{
    /// <summary>
    /// Computes a safe output path that never overwrites <paramref name="inputPath"/> unless <paramref name="overwriteConfirmed"/> is <c>true</c>.
    /// </summary>
    public static string ResolveOutputPath(string inputPath, bool overwriteConfirmed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (overwriteConfirmed)
        {
            return inputPath;
        }

        var dir = Path.GetDirectoryName(inputPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        var ext = Path.GetExtension(inputPath);
        return Path.Combine(dir, $"{stem}-compressed{ext}");
    }
}
