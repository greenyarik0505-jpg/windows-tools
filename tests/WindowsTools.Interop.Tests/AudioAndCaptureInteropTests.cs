using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>Verifies WASAPI loopback and Direct3D11 GraphicsCapture CsWin32 interop wrappers.</summary>
public sealed class AudioAndCaptureInteropTests
{
    /// <summary>Verifies Direct3D11 WinRT device creation succeeds and handles null window capture requests safely.</summary>
    [Fact]
    public void CreatesAndDisposesDirect3DDeviceSafely()
    {
        using var device = WindowCaptureInterop.CreateDirect3DDevice();
        Assert.NotNull(device);
        Assert.Null(WindowCaptureInterop.TryCreateItemForWindow(0));
    }

    /// <summary>Verifies WASAPI loopback opens or degrades cleanly and releases handles on Dispose.</summary>
    [Fact]
    public void OpensAndDisposesLoopbackSessionWithoutThrowing()
    {
        using var session = AudioLoopbackInterop.TryOpenDefaultOutputLoopback();
        if (session is not null)
        {
            Assert.True(session.SampleRate > 0);
            Span<float> buffer = stackalloc float[256];
            var count = session.ReadMonoSamples(buffer);
            Assert.InRange(count, 0, buffer.Length);
        }
    }
}
