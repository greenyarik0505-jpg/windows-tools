namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Represents a single scratchpad note.
/// </summary>
public sealed record ScratchpadNote(
    string Id,
    string Title,
    string Content,
    bool IsPinned,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Persisted settings for the Scratchpad utility.
/// </summary>
public sealed class ScratchpadSettings
{
    /// <summary>
    /// Saved notes ordered by pin state and last update.
    /// </summary>
    public List<ScratchpadNote> Notes { get; set; } = [];
}
