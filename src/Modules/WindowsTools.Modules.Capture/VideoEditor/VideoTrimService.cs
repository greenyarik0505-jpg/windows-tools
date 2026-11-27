namespace WindowsTools.Modules.Capture.VideoEditor;

/// <summary>
/// Output container format for post-recording export.
/// </summary>
public enum VideoExportFormat
{
    /// <summary>MP4 (H.264/AAC).</summary>
    Mp4 = 0,

    /// <summary>Animated GIF.</summary>
    Gif = 1
}

/// <summary>
/// Describes a trim and cut plan for a recorded video.
/// </summary>
public sealed record VideoTrimPlan(
    TimeSpan TrimStart,
    TimeSpan TrimEnd,
    IReadOnlyList<(TimeSpan Start, TimeSpan End)> CutRanges,
    VideoExportFormat Format,
    bool PreferStreamCopy)
{
    /// <summary>
    /// Validates that trim and cut ranges are ordered and within <paramref name="totalDuration"/>.
    /// </summary>
    public bool IsValid(TimeSpan totalDuration)
    {
        if (TrimStart < TimeSpan.Zero || TrimEnd <= TrimStart || TrimEnd > totalDuration)
        {
            return false;
        }

        foreach (var (start, end) in CutRanges)
        {
            if (start < TrimStart || end <= start || end > TrimEnd)
            {
                return false;
            }
        }

        return true;
    }
}
