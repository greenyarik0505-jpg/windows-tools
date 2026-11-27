namespace WindowsTools.Modules.Capture.Annotations;

/// <summary>
/// Supported annotation tool kinds.
/// </summary>
public enum AnnotationKind
{
    /// <summary>Directional arrow.</summary>
    Arrow = 0,

    /// <summary>Rectangle outline.</summary>
    Rectangle = 1,

    /// <summary>Text callout.</summary>
    Text = 2,

    /// <summary>Translucent highlighter stroke.</summary>
    Highlighter = 3,

    /// <summary>Irreversible pixelate/blur region.</summary>
    Blur = 4,

    /// <summary>Numbered step badge.</summary>
    NumberedStep = 5,

    /// <summary>Crop rectangle.</summary>
    Crop = 6
}

/// <summary>
/// Represents a single editable annotation object before export.
/// </summary>
public sealed record AnnotationItem(
    Guid Id,
    AnnotationKind Kind,
    double X,
    double Y,
    double Width,
    double Height,
    string? Text = null,
    int StepNumber = 0);

/// <summary>
/// Object-based annotation document with full undo/redo history.
/// </summary>
public sealed class AnnotationDocument
{
    private readonly List<AnnotationItem> _items = [];
    private readonly Stack<IReadOnlyList<AnnotationItem>> _undoStack = [];
    private readonly Stack<IReadOnlyList<AnnotationItem>> _redoStack = [];

    /// <summary>
    /// Gets the current annotation objects.
    /// </summary>
    public IReadOnlyList<AnnotationItem> Items => _items;

    /// <summary>
    /// Gets whether an undo operation is available.
    /// </summary>
    public bool CanUndo => _undoStack.Count > 0;

    /// <summary>
    /// Gets whether a redo operation is available.
    /// </summary>
    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// Adds an annotation object and records an undo snapshot.
    /// </summary>
    public void Add(AnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        PushSnapshot();
        _items.Add(item);
        _redoStack.Clear();
    }

    /// <summary>
    /// Removes an annotation object by identifier and records an undo snapshot.
    /// </summary>
    public bool Remove(Guid id)
    {
        var index = _items.FindIndex(i => i.Id == id);
        if (index < 0)
        {
            return false;
        }

        PushSnapshot();
        _items.RemoveAt(index);
        _redoStack.Clear();
        return true;
    }

    /// <summary>
    /// Undoes the last modification.
    /// </summary>
    public bool Undo()
    {
        if (_undoStack.Count == 0)
        {
            return false;
        }

        _redoStack.Push([.. _items]);
        _items.Clear();
        _items.AddRange(_undoStack.Pop());
        return true;
    }

    /// <summary>
    /// Redoes the last undone modification.
    /// </summary>
    public bool Redo()
    {
        if (_redoStack.Count == 0)
        {
            return false;
        }

        _undoStack.Push([.. _items]);
        _items.Clear();
        _items.AddRange(_redoStack.Pop());
        return true;
    }

    private void PushSnapshot() => _undoStack.Push([.. _items]);
}
