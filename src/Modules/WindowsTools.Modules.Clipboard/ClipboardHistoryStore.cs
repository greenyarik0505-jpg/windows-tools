namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Represents a single text entry in the local clipboard history.
/// </summary>
public sealed record ClipboardEntry(
    Guid Id,
    string Text,
    DateTimeOffset CopiedAt,
    bool IsPinned = false);

/// <summary>
/// In-memory local clipboard history store with item-count and retention-age limits,
/// pause support, and case-insensitive search.
/// </summary>
public sealed class ClipboardHistoryStore(
    int maxItems = 100,
    TimeSpan? maxAge = null,
    TimeProvider? timeProvider = null)
{
    private readonly int _maxItems = Math.Max(1, maxItems);
    private readonly TimeSpan _maxAge = maxAge ?? TimeSpan.FromDays(7);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly List<ClipboardEntry> _entries = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Gets or sets a value indicating whether recording new clipboard items is paused.
    /// </summary>
    public bool IsPaused { get; set; }

    /// <summary>
    /// Adds text to history unless recording is paused or the text is empty.
    /// </summary>
    public void Add(string text)
    {
        if (IsPaused || string.IsNullOrEmpty(text))
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            PruneExpired(now);

            var existingIndex = _entries.FindIndex(e => string.Equals(e.Text, text, StringComparison.Ordinal));
            var isPinned = false;
            if (existingIndex >= 0)
            {
                isPinned = _entries[existingIndex].IsPinned;
                _entries.RemoveAt(existingIndex);
            }

            _entries.Insert(0, new ClipboardEntry(Guid.NewGuid(), text, now, isPinned));
            EnforceMaxItems();
        }
    }

    /// <summary>
    /// Returns a snapshot of entries matching an optional search query.
    /// </summary>
    public IReadOnlyList<ClipboardEntry> Search(string? query = null)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            PruneExpired(now);
            if (string.IsNullOrWhiteSpace(query))
            {
                return [.. _entries];
            }

            var trimmed = query.Trim();
            return _entries
                .Where(e => e.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    /// <summary>
    /// Clears all entries (or only unpinned entries when <paramref name="includePinned"/> is <see langword="false"/>).
    /// </summary>
    public void Clear(bool includePinned = true)
    {
        lock (_gate)
        {
            if (includePinned)
            {
                _entries.Clear();
            }
            else
            {
                _entries.RemoveAll(e => !e.IsPinned);
            }
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        _entries.RemoveAll(e => !e.IsPinned && (now - e.CopiedAt) > _maxAge);
    }

    private void EnforceMaxItems()
    {
        while (_entries.Count > _maxItems)
        {
            var lastUnpinned = _entries.FindLastIndex(e => !e.IsPinned);
            if (lastUnpinned < 0)
            {
                break;
            }

            _entries.RemoveAt(lastUnpinned);
        }
    }
}
