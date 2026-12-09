namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Platform backend for snapshotting, replacing with plain text, pasting, and restoring the clipboard.
/// </summary>
public interface IPlainTextClipboardBackend
{
    /// <summary>Captures the current clipboard contents so they can be restored later.</summary>
    object? CaptureSnapshot();

    /// <summary>Reads the clipboard as plain text.</summary>
    bool TryGetPlainText(out string? text);

    /// <summary>Replaces the clipboard contents with plain text only.</summary>
    void SetPlainText(string text);

    /// <summary>Sends Ctrl+V to the foreground window.</summary>
    void SendPasteShortcut();

    /// <summary>Restores a snapshot taken by <see cref="CaptureSnapshot"/>.</summary>
    void RestoreSnapshot(object? snapshot);
}

/// <summary>
/// Pastes clipboard text without formatting while preserving the original clipboard contents
/// and suppressing duplicate history recording.
/// </summary>
/// <param name="backend">Clipboard backend.</param>
/// <param name="restoreDelay">
/// How long to wait after sending Ctrl+V before restoring the original clipboard. The target app reads
/// the clipboard asynchronously when it handles the keystroke; restoring immediately would make it paste
/// the original (formatted) content. Defaults to 400 ms.
/// </param>
/// <param name="delay">Delay implementation; tests replace it to control time.</param>
public sealed class PlainTextPasteService(
    IPlainTextClipboardBackend backend,
    TimeSpan? restoreDelay = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>
    /// Extra time after restoring during which history stays suppressed: clipboard update
    /// notifications for the restore arrive asynchronously.
    /// </summary>
    public static readonly TimeSpan SuppressionGrace = TimeSpan.FromMilliseconds(150);

    private readonly TimeSpan _restoreDelay = restoreDelay ?? TimeSpan.FromMilliseconds(400);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private int _suppressionCount;

    /// <summary>
    /// Gets a value indicating whether clipboard history listeners should ignore the current transient change.
    /// </summary>
    public bool IsSuppressingHistory => Volatile.Read(ref _suppressionCount) > 0;

    /// <summary>
    /// Pastes the current clipboard text as plain text and restores the original clipboard snapshot
    /// after the target application had time to read it.
    /// </summary>
    /// <param name="ct">Cancels the wait; the original clipboard is still restored.</param>
    /// <returns><see langword="true"/> when a paste was sent.</returns>
    public async Task<bool> PasteAsPlainTextAsync(CancellationToken ct = default)
    {
        if (!backend.TryGetPlainText(out var plainText) || string.IsNullOrEmpty(plainText))
        {
            return false;
        }

        var snapshot = backend.CaptureSnapshot();
        Interlocked.Increment(ref _suppressionCount);
        try
        {
            backend.SetPlainText(plainText);
            backend.SendPasteShortcut();
            await WaitAsync(_restoreDelay, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            backend.RestoreSnapshot(snapshot);
            await WaitAsync(SuppressionGrace, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Decrement(ref _suppressionCount);
        }
    }

    private async Task WaitAsync(TimeSpan duration, CancellationToken ct)
    {
        try
        {
            await _delay(duration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation only shortens the wait; restoring must still happen.
        }
    }
}
