using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Manages scratchpad notes and their persistence.
/// </summary>
public sealed class ScratchpadController : IDisposable
{
    internal const string SettingsSection = "tools.scratchpad";

    private readonly ISettingsStore _settingsStore;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly List<ScratchpadNote> _notes = [];

    /// <summary>
    /// Initializes a new instance of <see cref="ScratchpadController"/>.
    /// </summary>
    public ScratchpadController(ISettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        _settingsStore = settingsStore;
    }

    /// <summary>
    /// Gets a snapshot of the current notes ordered with pinned notes first, then most recently updated.
    /// </summary>
    public IReadOnlyList<ScratchpadNote> Notes
    {
        get
        {
            lock (_gate)
            {
                return _notes
                    .OrderByDescending(n => n.IsPinned)
                    .ThenByDescending(n => n.UpdatedAt)
                    .ToList();
            }
        }
    }

    /// <summary>
    /// Loads saved notes from the settings store.
    /// </summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore
            .LoadAsync(SettingsSection, new ScratchpadSettings(), ct)
            .ConfigureAwait(false);

        lock (_gate)
        {
            _notes.Clear();
            _notes.AddRange(settings.Notes);
        }
    }

    /// <summary>
    /// Adds a new note and persists the updated list.
    /// </summary>
    public async Task<ScratchpadNote> AddNoteAsync(string title, string content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        var note = new ScratchpadNote(
            Guid.NewGuid().ToString("N"),
            title.Trim(),
            content ?? string.Empty,
            IsPinned: false,
            UpdatedAt: DateTimeOffset.UtcNow);

        lock (_gate)
        {
            _notes.Add(note);
        }

        await SaveAsync(ct).ConfigureAwait(false);
        return note;
    }

    /// <summary>
    /// Updates an existing note's content and persists the change.
    /// </summary>
    public async Task<bool> UpdateContentAsync(string id, string content, CancellationToken ct = default)
    {
        var updated = false;
        lock (_gate)
        {
            var index = _notes.FindIndex(n => n.Id == id);
            if (index >= 0)
            {
                _notes[index] = _notes[index] with
                {
                    Content = content ?? string.Empty,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                updated = true;
            }
        }

        if (updated)
        {
            await SaveAsync(ct).ConfigureAwait(false);
        }

        return updated;
    }

    /// <summary>
    /// Toggles the pinned state of a note.
    /// </summary>
    public async Task<bool> TogglePinAsync(string id, CancellationToken ct = default)
    {
        var updated = false;
        lock (_gate)
        {
            var index = _notes.FindIndex(n => n.Id == id);
            if (index >= 0)
            {
                _notes[index] = _notes[index] with
                {
                    IsPinned = !_notes[index].IsPinned,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                updated = true;
            }
        }

        if (updated)
        {
            await SaveAsync(ct).ConfigureAwait(false);
        }

        return updated;
    }

    /// <summary>
    /// Deletes a note by identifier.
    /// </summary>
    public async Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        bool removed;
        lock (_gate)
        {
            removed = _notes.RemoveAll(n => n.Id == id) > 0;
        }

        if (removed)
        {
            await SaveAsync(ct).ConfigureAwait(false);
        }

        return removed;
    }

    /// <summary>
    /// Releases resources used to serialize saves.
    /// </summary>
    public void Dispose() => _saveGate.Dispose();

    // Serializes writes and snapshots the list while holding the save gate so the last write
    // always contains every mutation that completed before it.
    private async Task SaveAsync(CancellationToken ct)
    {
        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ScratchpadSettings snapshot;
            lock (_gate)
            {
                snapshot = new ScratchpadSettings { Notes = [.. _notes] };
            }

            await _settingsStore.SaveAsync(SettingsSection, snapshot, ct).ConfigureAwait(false);
        }
        finally
        {
            _saveGate.Release();
        }
    }
}
