using System.Text.Json;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Represents a floating Scratchpad note.
/// </summary>
public sealed class ScratchpadNote
{
    /// <summary>
    /// Gets or sets the unique note identifier.
    /// </summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the note title.
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the note text content.
    /// </summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the floating note window stays on top of other windows.
    /// </summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>
    /// Gets or sets the last modification timestamp in UTC.
    /// </summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Manages multiple Scratchpad notes with crash-safe atomic file persistence.
/// </summary>
public sealed class ScratchpadService
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _notesDirectory;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScratchpadService"/> class.
    /// </summary>
    /// <param name="notesDirectory">Optional directory override for storing note JSON files.</param>
    public ScratchpadService(string? notesDirectory = null)
    {
        _notesDirectory = string.IsNullOrWhiteSpace(notesDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "WindowsTools",
                "scratchpad")
            : notesDirectory;
    }

    /// <summary>
    /// Loads all persisted notes ordered by most recently updated.
    /// </summary>
    public async Task<IReadOnlyList<ScratchpadNote>> LoadAllAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(_notesDirectory))
        {
            return [];
        }

        var notes = new List<ScratchpadNote>();
        foreach (var file in Directory.EnumerateFiles(_notesDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var stream = File.OpenRead(file);
                var note = await JsonSerializer.DeserializeAsync<ScratchpadNote>(stream, _jsonOptions, ct)
                    .ConfigureAwait(false);
                if (note is not null)
                {
                    notes.Add(note);
                }
            }
            catch (JsonException)
            {
                // Skip corrupted partial files without losing other notes.
            }
        }

        return notes.OrderByDescending(static n => n.UpdatedAtUtc).ToList();
    }

    /// <summary>
    /// Saves a note atomically using a temporary file and replace so content is preserved across crashes.
    /// </summary>
    public async Task SaveNoteAsync(ScratchpadNote note, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(note);
        Directory.CreateDirectory(_notesDirectory);

        note.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var targetPath = GetNotePath(note.Id);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, note, _jsonOptions, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        File.Move(tempPath, targetPath, overwrite: true);
    }

    /// <summary>
    /// Deletes a note by identifier.
    /// </summary>
    public void DeleteNote(Guid noteId)
    {
        var path = GetNotePath(noteId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string GetNotePath(Guid noteId) => Path.Combine(_notesDirectory, $"{noteId:N}.json");
}
