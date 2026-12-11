namespace WindowsTools.Modules.Capture.Recording;

/// <summary>
/// Represents a trim range for post-recording editing.
/// </summary>
public sealed record TrimRange(TimeSpan Start, TimeSpan End)
{
    /// <summary>
    /// Duration of the trimmed clip.
    /// </summary>
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Manages post-recording trim and export parameters.
/// </summary>
public sealed class RecordingEditorController
{
    /// <summary>
    /// Validates and creates a trim range within <paramref name="totalDuration"/>.
    /// </summary>
    public static TrimRange CreateTrimRange(TimeSpan start, TimeSpan end, TimeSpan totalDuration)
    {
        if (start < TimeSpan.Zero || end > totalDuration || start >= end)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Invalid trim range.");
        }

        return new TrimRange(start, end);
    }
}
