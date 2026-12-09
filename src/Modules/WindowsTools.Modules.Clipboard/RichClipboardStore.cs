namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Format kind of a stored clipboard item.
/// </summary>
public enum ClipboardItemKind
{
    Text = 0,
    Html = 1,
    Image = 2,
    Files = 3,
}

/// <summary>
/// Represents a rich clipboard entry supporting text, HTML, image file paths, and file lists.
/// </summary>
public sealed record RichClipboardEntry(
    Guid Id,
    ClipboardItemKind Kind,
    string? Text,
    string? Html,
    string? ImageFilePath,
    long ImageBytes,
    IReadOnlyList<string> FilePaths,
    DateTimeOffset CopiedAt,
    bool IsPinned = false);

/// <summary>
/// Store for rich clipboard items (text, HTML, images, file lists) with pinning and image size limits.
/// </summary>
public sealed class RichClipboardStore(
    int maxItems = 100,
    long maxTotalImageBytes = 100 * 1024 * 1024)
{
    private readonly int _maxItems = Math.Max(1, maxItems);
    private readonly long _maxTotalImageBytes = Math.Max(1, maxTotalImageBytes);
    private readonly List<RichClipboardEntry> _entries = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Adds a rich entry to the store, evicting oldest unpinned items if limits are exceeded.
    /// </summary>
    public void Add(RichClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_gate)
        {
            _entries.Insert(0, entry);
            EnforceLimits();
        }
    }

    /// <summary>
    /// Toggles the pinned state of the entry with <paramref name="id"/>.
    /// </summary>
    public bool TogglePin(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return false;
            }

            var current = _entries[index];
            _entries[index] = current with { IsPinned = !current.IsPinned };
            return true;
        }
    }

    /// <summary>
    /// Returns a snapshot of all stored entries.
    /// </summary>
    public IReadOnlyList<RichClipboardEntry> GetAll()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    private void EnforceLimits()
    {
        while (_entries.Count > _maxItems)
        {
            var idx = _entries.FindLastIndex(e => !e.IsPinned);
            if (idx < 0)
            {
                break;
            }

            _entries.RemoveAt(idx);
        }

        while (_entries.Where(e => e.Kind == ClipboardItemKind.Image).Sum(e => e.ImageBytes) > _maxTotalImageBytes)
        {
            var idx = _entries.FindLastIndex(e => !e.IsPinned && e.Kind == ClipboardItemKind.Image);
            if (idx < 0)
            {
                break;
            }

            _entries.RemoveAt(idx);
        }
    }
}
