using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.System.Com;

namespace WindowsTools.Interop;

/// <summary>
/// Sets the desktop wallpaper using the Win32 <c>IDesktopWallpaper</c> COM API (works unpackaged).
/// </summary>
public interface IDesktopWallpaperInterop
{
    /// <summary>
    /// Applies <paramref name="filePath"/> as the wallpaper on all monitors.
    /// </summary>
    bool TrySetWallpaper(string filePath);
}

/// <inheritdoc />
public sealed class DesktopWallpaperInterop : IDesktopWallpaperInterop
{
    private static readonly Guid DesktopWallpaperClassId = new("C2CF3110-460E-4fc1-B9D0-8A1C0C9089FF");

    /// <inheritdoc />
    public unsafe bool TrySetWallpaper(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        var fullPath = Path.GetFullPath(filePath);
        try
        {
            var clsid = DesktopWallpaperClassId;
            var iid = IID_IDesktopWallpaper;
            PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, out var obj).ThrowOnFailure();
            var desktop = (IDesktopWallpaper)obj;
            var hr = desktop.SetWallpaper(null, fullPath);
            Marshal.ReleaseComObject(desktop);
            return hr >= 0;
        }
        catch (COMException)
        {
            return false;
        }
        catch (InvalidCastException)
        {
            return false;
        }
    }

    private static readonly Guid IID_IDesktopWallpaper = new("B92B56A9-8B55-4E14-9A89-0199BBB6F93B");

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig]
        int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

        [PreserveSig]
        int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);

        [PreserveSig]
        int GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorDevicePath);

        [PreserveSig]
        int GetMonitorDevicePathCount(out uint count);

        [PreserveSig]
        int SetPosition(int position);

        [PreserveSig]
        int GetPosition(out int position);
    }
}