using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Manages picked color history and screen sampling.
/// </summary>
public sealed class ColorPickerController
{
    private const int _maxHistory = 12;

    private readonly IScreenColorSamplerInterop _screenSampler;
    private readonly List<ColorSample> _history = [];

    /// <summary>
    /// Initializes a new instance of <see cref="ColorPickerController"/>.
    /// </summary>
    public ColorPickerController(IScreenColorSamplerInterop screenSampler)
    {
        ArgumentNullException.ThrowIfNull(screenSampler);
        _screenSampler = screenSampler;
    }

    /// <summary>
    /// Recently picked colors, most recent first.
    /// </summary>
    public IReadOnlyList<ColorSample> History => _history;

    /// <summary>
    /// Samples the pixel currently under the system cursor.
    /// </summary>
    public bool TrySampleUnderCursor(out ColorSample sample)
    {
        var (x, y) = WindowPlacementInterop.GetCursorPosition();
        if (!_screenSampler.TryGetRgbAt(x, y, out var r, out var g, out var b))
        {
            sample = new ColorSample(0, 0, 0);
            return false;
        }

        sample = new ColorSample(r, g, b);
        return true;
    }

    /// <summary>
    /// Records a newly picked color at the front of the history.
    /// </summary>
    public void RecordPick(ColorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _history.RemoveAll(c => c == sample);
        _history.Insert(0, sample);
        if (_history.Count > _maxHistory)
        {
            _history.RemoveRange(_maxHistory, _history.Count - _maxHistory);
        }
    }
}
