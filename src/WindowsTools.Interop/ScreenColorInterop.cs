using Windows.Win32;
using Windows.Win32.Foundation;

namespace WindowsTools.Interop;

/// <summary>
/// Samples screen pixel colors using Win32 GDI.
/// </summary>
public interface IScreenColorInterop
{
    /// <summary>
    /// Reads the RGB color at the specified physical screen coordinates.
    /// </summary>
    (byte R, byte G, byte B)? GetPixelColor(int screenX, int screenY);
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IScreenColorInterop"/>.
/// </summary>
public sealed class ScreenColorInterop : IScreenColorInterop
{
    /// <inheritdoc />
    public (byte R, byte G, byte B)? GetPixelColor(int screenX, int screenY)
    {
        var hdc = PInvoke.GetDC(HWND.Null);
        if (hdc.IsNull)
        {
            return null;
        }

        try
        {
            var colorRef = PInvoke.GetPixel(hdc, screenX, screenY);
            if (colorRef.Value == 0xFFFFFFFF)
            {
                return null;
            }

            var r = (byte)(colorRef.Value & 0xFF);
            var g = (byte)((colorRef.Value >> 8) & 0xFF);
            var b = (byte)((colorRef.Value >> 16) & 0xFF);
            return (r, g, b);
        }
        finally
        {
            _ = PInvoke.ReleaseDC(HWND.Null, hdc);
        }
    }
}
