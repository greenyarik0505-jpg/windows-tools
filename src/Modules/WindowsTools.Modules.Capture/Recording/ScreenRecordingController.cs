namespace WindowsTools.Modules.Capture.Recording;

/// <summary>
/// Options for a screen recording session.
/// </summary>
public sealed record RecordingOptions(
    bool IncludeSystemAudio,
    bool IncludeMicrophone,
    int FrameRate = 30);

/// <summary>
/// Coordinates screen recording start, pause, resume, and stop.
/// </summary>
public sealed class ScreenRecordingController
{
    /// <summary>
    /// Whether a recording is currently in progress.
    /// </summary>
    public bool IsRecording { get; private set; }

    /// <summary>
    /// Whether the active recording is paused.
    /// </summary>
    public bool IsPaused { get; private set; }

    /// <summary>
    /// Active recording options.
    /// </summary>
    public RecordingOptions? CurrentOptions { get; private set; }

    /// <summary>
    /// Starts a new recording session.
    /// </summary>
    public void Start(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        CurrentOptions = options;
        IsRecording = true;
        IsPaused = false;
    }

    /// <summary>
    /// Pauses the active recording.
    /// </summary>
    public void Pause()
    {
        if (IsRecording)
        {
            IsPaused = true;
        }
    }

    /// <summary>
    /// Resumes a paused recording.
    /// </summary>
    public void Resume()
    {
        if (IsRecording)
        {
            IsPaused = false;
        }
    }

    /// <summary>
    /// Stops the recording session.
    /// </summary>
    public void Stop()
    {
        IsRecording = false;
        IsPaused = false;
    }
}
