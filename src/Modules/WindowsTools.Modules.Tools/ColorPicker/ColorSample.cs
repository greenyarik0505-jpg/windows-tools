using System.Globalization;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Represents an RGB color sample with formatting helpers.
/// </summary>
public sealed record ColorSample(byte R, byte G, byte B)
{
    /// <summary>
    /// Formats the color as #RRGGBB.
    /// </summary>
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>
    /// Formats the color as rgb(r, g, b).
    /// </summary>
    public string ToRgb() => $"rgb({R}, {G}, {B})";

    /// <summary>
    /// Formats the color as hsl(h, s%, l%).
    /// </summary>
    public string ToHsl()
    {
        var r = R / 255.0;
        var g = G / 255.0;
        var b = B / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;

        double h = 0;
        double s = 0;

        if (Math.Abs(max - min) > 1e-6)
        {
            var d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

            if (Math.Abs(max - r) < 1e-6)
            {
                h = (g - b) / d + (g < b ? 6.0 : 0.0);
            }
            else if (Math.Abs(max - g) < 1e-6)
            {
                h = (b - r) / d + 2.0;
            }
            else
            {
                h = (r - g) / d + 4.0;
            }

            h /= 6.0;
        }

        var hDeg = Math.Round(h * 360.0);
        var sPct = Math.Round(s * 100.0);
        var lPct = Math.Round(l * 100.0);
        return string.Format(CultureInfo.InvariantCulture, "hsl({0}, {1}%, {2}%)", hDeg, sPct, lPct);
    }
}
