namespace WindowsTools.Modules.Capture.Recording;

/// <summary>
/// Options for a screen recording session.
/// </summary>
public sealed record RecordingOptions(
    bool CaptureSystemAudio = true,
    bool CaptureMicrophone = false,
    bool ShowMouseClicks = false,
    int CountdownSeconds = 3);

/// <summary>
/// Lifecycle state of <see cref="ScreenRecorderController"/>.
/// </summary>
public enum RecordingState
{
    /// <summary>No active recording.</summary>
    Idle = 0,

    /// <summary>Countdown before recording starts.</summary>
    Countdown = 1,

    /// <summary>Actively recording frames and audio.</summary>
    Recording = 2,

    /// <summary>Flushing and finalizing output file.</summary>
    Finalizing = 3
}

/// <summary>
/// Tracks crash-safe recording state and partial segment output paths.
/// </summary>
public sealed class ScreenRecorderController
{
    /// <summary>
    /// Gets the current recording state.
    /// </summary>
    public RecordingState State { get; private set; } = RecordingState.Idle;

    /// <summary>
    /// Gets the active temporary recording file path so partial data is preserved if an encoder fails.
    /// </summary>
    public string? ActiveSegmentPath { get; private set; }

    /// <summary>
    /// Begins a recording session and allocates a crash-safe segment path.
    /// </summary>
    public string StartSession(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        var fileName = $"recording-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.mp4.part";
        ActiveSegmentPath = Path.Combine(outputDirectory, fileName);
        State = RecordingState.Recording;
        return ActiveSegmentPath;
    }

    /// <summary>
    /// Finalizes a recording session, preserving the partial segment if <paramref name="encoderSucceeded"/> is <c>false</c>.
    /// </summary>
    public string? CompleteSession(bool encoderSucceeded)
    {
        var path = ActiveSegmentPath;
        State = RecordingState.Idle;
        ActiveSegmentPath = null;

        if (!encoderSucceeded || string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var finalPath = path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            ? path[..^5]
            : path;

        if (File.Exists(path))
        {
            File.Move(path, finalPath, overwrite: true);
        }

        return finalPath;
    }
}
