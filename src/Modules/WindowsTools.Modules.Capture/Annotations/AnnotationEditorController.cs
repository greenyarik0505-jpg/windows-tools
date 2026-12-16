namespace WindowsTools.Modules.Capture.Annotations;

/// <summary>
/// Supported annotation tool types.
/// </summary>
public enum AnnotationTool
{
    /// <summary>Directional arrow pointer.</summary>
    Arrow,

    /// <summary>Rectangular outline or box.</summary>
    Rectangle,

    /// <summary>Translucent marker highlight.</summary>
    Highlight,

    /// <summary>Privacy blur or pixelation region.</summary>
    Blur,

    /// <summary>Text label overlay.</summary>
    Text,

    /// <summary>Sequential numbered callout badge.</summary>
    StepNumber
}

/// <summary>
/// Represents a single annotation shape on a screenshot.
/// </summary>
public sealed record AnnotationItem(
    string Id,
    AnnotationTool Tool,
    double X,
    double Y,
    double Width,
    double Height,
    string ColorHex,
    string? Text = null);

/// <summary>
/// Manages screenshot annotations with undo/redo support.
/// </summary>
public sealed class AnnotationEditorController
{
    private readonly List<AnnotationItem> _items = [];
    private readonly Stack<AnnotationItem> _redoStack = new();

    /// <summary>
    /// Current annotations on the canvas.
    /// </summary>
    public IReadOnlyList<AnnotationItem> Items => _items;

    /// <summary>
    /// Adds an annotation and clears the redo stack.
    /// </summary>
    public void Add(AnnotationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
        _redoStack.Clear();
    }

    /// <summary>
    /// Undoes the most recent annotation.
    /// </summary>
    public bool Undo()
    {
        if (_items.Count == 0)
        {
            return false;
        }

        var last = _items[^1];
        _items.RemoveAt(_items.Count - 1);
        _redoStack.Push(last);
        return true;
    }

    /// <summary>
    /// Redoes the most recently undone annotation.
    /// </summary>
    public bool Redo()
    {
        if (_redoStack.Count == 0)
        {
            return false;
        }

        _items.Add(_redoStack.Pop());
        return true;
    }
}
