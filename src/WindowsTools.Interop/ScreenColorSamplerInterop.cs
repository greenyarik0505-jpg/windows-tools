using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace WindowsTools.Interop;

/// <summary>
/// Samples the RGB color of a pixel on the screen using GDI <c>GetPixel</c>.
/// </summary>
public interface IScreenColorSamplerInterop
{
    /// <summary>
    /// Reads the pixel color at screen coordinates <paramref name="x"/> and <paramref name="y"/>.
    /// </summary>
    bool TryGetRgbAt(int x, int y, out byte r, out byte g, out byte b);
}

/// <inheritdoc />
public sealed class ScreenColorSamplerInterop : IScreenColorSamplerInterop
{
    private const uint ClrInvalid = 0xFFFFFFFF;

    /// <inheritdoc />
    public bool TryGetRgbAt(int x, int y, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;

        var hdc = PInvoke.GetDC(HWND.Null);
        if (hdc.IsNull)
        {
            return false;
        }

        try
        {
            var colorRef = (uint)PInvoke.GetPixel(hdc, x, y);
            if (colorRef == ClrInvalid)
            {
                return false;
            }

            r = (byte)(colorRef & 0xFF);
            g = (byte)((colorRef >> 8) & 0xFF);
            b = (byte)((colorRef >> 16) & 0xFF);
            return true;
        }
        finally
        {
            _ = PInvoke.ReleaseDC(HWND.Null, hdc);
        }
    }
}