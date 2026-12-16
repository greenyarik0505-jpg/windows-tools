using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.System.WinRT.Graphics.Capture;
using WinRT;

namespace WindowsTools.Interop;

/// <summary>Creates Direct3D11 WinRT capture devices and window <see cref="GraphicsCaptureItem"/> instances via CsWin32.</summary>
public static unsafe class WindowCaptureInterop
{
    /// <summary>
    /// Creates a hardware (or WARP fallback) <see cref="IDirect3DDevice"/> compatible with <see cref="Direct3D11CaptureFramePool"/>.
    /// </summary>
    public static IDirect3DDevice CreateDirect3DDevice()
    {
        var hr = PInvoke.D3D11CreateDevice(
            null,
            D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE,
            HMODULE.Null,
            D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            null,
            7, // D3D11_SDK_VERSION
            out var d3dDevice,
            out _,
            out _);

        if (hr.Failed)
        {
            PInvoke.D3D11CreateDevice(
                null,
                D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP,
                HMODULE.Null,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                null,
                7,
                out d3dDevice,
                out _,
                out _).ThrowOnFailure();
        }

        try
        {
            var dxgiDevice = (IDXGIDevice)d3dDevice;
            PInvoke.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable).ThrowOnFailure();
            var abi = Marshal.GetIUnknownForObject(inspectable);
            try
            {
                return MarshalInterface<IDirect3DDevice>.FromAbi(abi);
            }
            finally
            {
                Marshal.Release(abi);
            }
        }
        finally
        {
            if (Marshal.IsComObject(d3dDevice))
            {
                Marshal.ReleaseComObject(d3dDevice);
            }
        }
    }

    /// <summary>Creates a <see cref="GraphicsCaptureItem"/> targeting the window handle <paramref name="hwnd"/>.</summary>
    public static GraphicsCaptureItem? TryCreateItemForWindow(nint hwnd)
    {
        if (hwnd == 0 || !GraphicsCaptureSession.IsSupported())
        {
            return null;
        }

        try
        {
            var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
            var guid = typeof(GraphicsCaptureItem).GUID;
            interop.CreateForWindow((HWND)hwnd, &guid, out var itemPtr);
            var abi = (nint)itemPtr;
            try
            {
                return GraphicsCaptureItem.FromAbi(abi);
            }
            finally
            {
                Marshal.Release(abi);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
    }
}
