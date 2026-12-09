namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Platform backend for snapshotting, replacing with plain text, pasting, and restoring the clipboard.
/// </summary>
public interface IPlainTextClipboardBackend
{
    object? CaptureSnapshot();
    bool TryGetPlainText(out string? text);
    void SetPlainText(string text);
    void SendPasteShortcut();
    void RestoreSnapshot(object? snapshot);
}

/// <summary>
/// Pastes clipboard text without formatting while preserving the original clipboard contents
/// and suppressing duplicate history recording.
/// </summary>
public sealed class PlainTextPasteService(IPlainTextClipboardBackend backend)
{
    /// <summary>
    /// Gets a value indicating whether clipboard history listeners should ignore the current transient change.
    /// </summary>
    public bool IsSuppressingHistory { get; private set; }

    /// <summary>
    /// Pastes the current clipboard text as plain text and restores the original clipboard snapshot.
    /// </summary>
    public bool PasteAsPlainText()
    {
        if (!backend.TryGetPlainText(out var plainText) || string.IsNullOrEmpty(plainText))
        {
            return false;
        }

        var snapshot = backend.CaptureSnapshot();
        IsSuppressingHistory = true;
        try
        {
            backend.SetPlainText(plainText);
            backend.SendPasteShortcut();
            return true;
        }
        finally
        {
            backend.RestoreSnapshot(snapshot);
            IsSuppressingHistory = false;
        }
    }
}
