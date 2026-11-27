using System.Globalization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Supported clipboard output formats for sampled colors.
/// </summary>
public enum ColorOutputFormat
{
    /// <summary>
    /// Hexadecimal notation (for example, <c>#FF8800</c>).
    /// </summary>
    Hex = 0,

    /// <summary>
    /// RGB notation (for example, <c>rgb(255, 136, 0)</c>).
    /// </summary>
    Rgb = 1,

    /// <summary>
    /// HSL notation (for example, <c>hsl(32, 100%, 50%)</c>).
    /// </summary>
    Hsl = 2
}

/// <summary>
/// Represents an RGB color sampled from the screen.
/// </summary>
public readonly record struct PickedColor(byte R, byte G, byte B)
{
    /// <summary>
    /// Formats the color in the requested notation.
    /// </summary>
    public string Format(ColorOutputFormat format) =>
        format switch
        {
            ColorOutputFormat.Rgb => $"rgb({R}, {G}, {B})",
            ColorOutputFormat.Hsl => FormatHsl(),
            _ => $"#{R:X2}{G:X2}{B:X2}"
        };

    private string FormatHsl()
    {
        var r = R / 255.0;
        var g = G / 255.0;
        var b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;

        double h = 0;
        double s = 0;

        var delta = max - min;
        if (delta > 0.0001)
        {
            s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
            if (Math.Abs(max - r) < 0.0001)
            {
                h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
            }
            else if (Math.Abs(max - g) < 0.0001)
            {
                h = ((b - r) / delta) + 2.0;
            }
            else
            {
                h = ((r - g) / delta) + 4.0;
            }

            h *= 60.0;
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "hsl({0}, {1}%, {2}%)",
            (int)Math.Round(h),
            (int)Math.Round(s * 100.0),
            (int)Math.Round(l * 100.0));
    }
}

/// <summary>
/// Samples screen colors and maintains a bounded history of recent picks.
/// </summary>
public sealed class ColorPickerService
{
    private const int _maxHistory = 16;

    private readonly IScreenColorInterop _screenColorInterop;
    private readonly List<PickedColor> _history = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ColorPickerService"/> class.
    /// </summary>
    public ColorPickerService(IScreenColorInterop screenColorInterop)
    {
        ArgumentNullException.ThrowIfNull(screenColorInterop);
        _screenColorInterop = screenColorInterop;
    }

    /// <summary>
    /// Gets or sets the preferred clipboard output format.
    /// </summary>
    public ColorOutputFormat OutputFormat { get; set; } = ColorOutputFormat.Hex;

    /// <summary>
    /// Gets recent sampled colors ordered from most recent to oldest.
    /// </summary>
    public IReadOnlyList<PickedColor> History => _history;

    /// <summary>
    /// Samples the pixel at physical screen coordinates and records it in history.
    /// </summary>
    public PickedColor? SampleAt(int screenX, int screenY)
    {
        var pixel = _screenColorInterop.GetPixelColor(screenX, screenY);
        if (pixel is not { } rgb)
        {
            return null;
        }

        var color = new PickedColor(rgb.R, rgb.G, rgb.B);
        _history.Remove(color);
        _history.Insert(0, color);
        if (_history.Count > _maxHistory)
        {
            _history.RemoveAt(_history.Count - 1);
        }

        return color;
    }
}
