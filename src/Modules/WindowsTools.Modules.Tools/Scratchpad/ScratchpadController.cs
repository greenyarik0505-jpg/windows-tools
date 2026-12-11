using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Manages scratchpad notes and their persistence.
/// </summary>
public sealed class ScratchpadController
{
    internal const string SettingsSection = "tools.scratchpad";

    private readonly ISettingsStore _settingsStore;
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
    /// Current notes ordered with pinned notes first, then most recently updated.
    /// </summary>
    public IReadOnlyList<ScratchpadNote> Notes => _notes
        .OrderByDescending(n => n.IsPinned)
        .ThenByDescending(n => n.UpdatedAt)
        .ToList();

    /// <summary>
    /// Loads saved notes from the settings store.
    /// </summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore
            .LoadAsync(SettingsSection, new ScratchpadSettings(), ct)
            .ConfigureAwait(false);
        _notes.Clear();
        _notes.AddRange(settings.Notes);
    }

    /// <summary>
    /// Adds a new note and persists the updated list.
    /// </summary>
    public async Task<ScratchpadNote> AddNoteAsync(string title, string content, CancellationToken ct = default)
    {
        var note = new ScratchpadNote(
            Guid.NewGuid().ToString("N"),
            string.IsNullOrWhiteSpace(title) ? "Note" : title.Trim(),
            content ?? string.Empty,
            IsPinned: false,
            UpdatedAt: DateTimeOffset.UtcNow);

        _notes.Add(note);
        await SaveAsync(ct).ConfigureAwait(false);
        return note;
    }

    /// <summary>
    /// Updates an existing note's content.
    /// </summary>
    public async Task<bool> UpdateContentAsync(string id, string content, CancellationToken ct = default)
    {
        var index = _notes.FindIndex(n => n.Id == id);
        if (index < 0)
        {
            return false;
        }

        _notes[index] = _notes[index] with
        {
            Content = content ?? string.Empty,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await SaveAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Toggles the pinned state of a note.
    /// </summary>
    public async Task<bool> TogglePinAsync(string id, CancellationToken ct = default)
    {
        var index = _notes.FindIndex(n => n.Id == id);
        if (index < 0)
        {
            return false;
        }

        _notes[index] = _notes[index] with
        {
            IsPinned = !_notes[index].IsPinned,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await SaveAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Deletes a note by identifier.
    /// </summary>
    public async Task<bool> DeleteNoteAsync(string id, CancellationToken ct = default)
    {
        var removed = _notes.RemoveAll(n => n.Id == id) > 0;
        if (removed)
        {
            await SaveAsync(ct).ConfigureAwait(false);
        }
        return removed;
    }

    private Task SaveAsync(CancellationToken ct) =>
        _settingsStore.SaveAsync(SettingsSection, new ScratchpadSettings { Notes = [.. _notes] }, ct);
}
