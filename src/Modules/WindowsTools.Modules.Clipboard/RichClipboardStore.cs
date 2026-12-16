namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Format kind of a stored clipboard item.
/// </summary>
public enum ClipboardItemKind
{
    /// <summary>Plain text.</summary>
    Text = 0,

    /// <summary>HTML fragment.</summary>
    Html = 1,

    /// <summary>Image saved to a file in the app data folder.</summary>
    Image = 2,

    /// <summary>List of file paths.</summary>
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
/// <remarks>
/// The store owns the image files of its entries: when an image entry is evicted or removed,
/// its file is deleted so the app data folder does not grow forever.
/// </remarks>
/// <param name="maxItems">Maximum number of entries.</param>
/// <param name="maxTotalImageBytes">Maximum total size of all stored images.</param>
/// <param name="maxSingleImageBytes">Images larger than this are not stored at all.</param>
/// <param name="deleteFile">Deletes an image file; tests replace it. Defaults to <see cref="File.Delete"/>.</param>
public sealed class RichClipboardStore(
    int maxItems = 100,
    long maxTotalImageBytes = 100 * 1024 * 1024,
    long maxSingleImageBytes = 20 * 1024 * 1024,
    Action<string>? deleteFile = null)
{
    private readonly int _maxItems = Math.Max(1, maxItems);
    private readonly long _maxTotalImageBytes = Math.Max(1, maxTotalImageBytes);
    private readonly long _maxSingleImageBytes = Math.Max(1, maxSingleImageBytes);
    private readonly Action<string> _deleteFile = deleteFile ?? File.Delete;
    private readonly List<RichClipboardEntry> _entries = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Adds a rich entry to the store, evicting oldest unpinned items if limits are exceeded.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> when the entry is an image above the single-image limit; its file is deleted.
    /// </returns>
    public bool Add(RichClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Kind == ClipboardItemKind.Image && entry.ImageBytes > _maxSingleImageBytes)
        {
            DeleteImageFile(entry);
            return false;
        }

        lock (_gate)
        {
            _entries.Insert(0, entry);
            EnforceLimits();
        }

        return true;
    }

    /// <summary>
    /// Removes the entry with <paramref name="id"/> and deletes its image file.
    /// </summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return false;
            }

            RemoveAt(index);
            return true;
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

    private void RemoveAt(int index)
    {
        var entry = _entries[index];
        _entries.RemoveAt(index);
        DeleteImageFile(entry);
    }

    private void DeleteImageFile(RichClipboardEntry entry)
    {
        if (entry.Kind != ClipboardItemKind.Image || string.IsNullOrEmpty(entry.ImageFilePath))
        {
            return;
        }

        try
        {
            _deleteFile(entry.ImageFilePath);
        }
        catch (IOException)
        {
            // Best effort: a locked or already deleted file must not break the clipboard history.
        }
        catch (UnauthorizedAccessException)
        {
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

            RemoveAt(idx);
        }

        while (_entries.Where(e => e.Kind == ClipboardItemKind.Image).Sum(e => e.ImageBytes) > _maxTotalImageBytes)
        {
            var idx = _entries.FindLastIndex(e => !e.IsPinned && e.Kind == ClipboardItemKind.Image);
            if (idx < 0)
            {
                break;
            }

            RemoveAt(idx);
        }
    }
}
