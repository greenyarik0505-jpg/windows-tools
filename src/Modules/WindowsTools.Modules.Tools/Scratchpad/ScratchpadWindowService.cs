using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Tracks floating note windows and closes them when the module stops.
/// </summary>
public sealed class ScratchpadWindowService
{
    private readonly ScratchpadController _controller;
    private readonly ILocalizationService _localization;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ScratchpadNoteWindow> _windows = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ScratchpadWindowService"/> class.
    /// </summary>
    public ScratchpadWindowService(ScratchpadController controller, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(localization);
        _controller = controller;
        _localization = localization;
    }

    /// <summary>
    /// Opens a floating always-on-top window for the note, or focuses it when already open.
    /// </summary>
    public void OpenNote(ScratchpadNote note)
    {
        ArgumentNullException.ThrowIfNull(note);

        ScratchpadNoteWindow? existing;
        lock (_gate)
        {
            _windows.TryGetValue(note.Id, out existing);
        }

        if (existing is not null)
        {
            existing.Activate();
            return;
        }

        var window = new ScratchpadNoteWindow(note, _controller, _localization, OnWindowClosed);
        lock (_gate)
        {
            _windows[note.Id] = window;
        }

        window.Activate();
    }

    /// <summary>
    /// Closes the floating window for the note, if any.
    /// </summary>
    public void CloseNote(string noteId)
    {
        ScratchpadNoteWindow? window;
        lock (_gate)
        {
            _windows.Remove(noteId, out window);
        }

        window?.Shutdown();
    }

    /// <summary>
    /// Closes every floating note window.
    /// </summary>
    public void CloseAll()
    {
        ScratchpadNoteWindow[] windows;
        lock (_gate)
        {
            windows = [.. _windows.Values];
            _windows.Clear();
        }

        foreach (var window in windows)
        {
            window.Shutdown();
        }
    }

    private void OnWindowClosed(string noteId, ScratchpadNoteWindow window)
    {
        lock (_gate)
        {
            if (_windows.TryGetValue(noteId, out var tracked) && ReferenceEquals(tracked, window))
            {
                _windows.Remove(noteId);
            }
        }
    }
}
