namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Manages picked color history.
/// </summary>
public sealed class ColorPickerController
{
    private const int MaxHistory = 12;
    private readonly List<ColorSample> _history = [];

    /// <summary>
    /// Recently picked colors, most recent first.
    /// </summary>
    public IReadOnlyList<ColorSample> History => _history;

    /// <summary>
    /// Records a newly picked color at the front of the history.
    /// </summary>
    public void RecordPick(ColorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _history.RemoveAll(c => c == sample);
        _history.Insert(0, sample);
        if (_history.Count > MaxHistory)
        {
            _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
        }
    }
}
