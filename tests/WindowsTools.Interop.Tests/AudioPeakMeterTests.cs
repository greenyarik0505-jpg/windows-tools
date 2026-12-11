using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies that the peak meter degrades without audio devices and reads sane levels with one.
/// </summary>
public sealed class AudioPeakMeterTests
{
    private const int _notFoundHResult = unchecked((int)0x80070490);

    /// <summary>No playback device: reads report "no level" without throwing and do not retry on every poll.</summary>
    [Fact]
    public void WithoutPlaybackDeviceReadsDegradeAndBackOff()
    {
        var enumerator = new NoDeviceEnumerator();
        using var meter = new AudioPeakMeter(() => enumerator);

        Assert.False(meter.TryGetPeak(out var peak));
        Assert.Equal(0f, peak);
        Assert.Equal(0, meter.GetChannelPeaks(new float[8]));
        Assert.Equal(1, enumerator.DefaultEndpointRequests);
    }

    /// <summary>The audio service cannot be created at all: reads report "no level" without throwing.</summary>
    [Fact]
    public void WhenEnumeratorCannotBeCreatedReadsDegrade()
    {
        using var meter = new AudioPeakMeter(() => throw NotFound());

        Assert.False(meter.TryGetPeak(out _));
        Assert.Equal(0, meter.GetChannelPeaks(new float[2]));
    }

    /// <summary>On a machine with a playback device the levels are in 0..1; without one the reads simply fail.</summary>
    [Fact]
    public async Task RealDefaultDeviceReturnsPeaksInRange()
    {
        await Task.Run(() =>
        {
            using var meter = new AudioPeakMeter();
            if (meter.TryGetPeak(out var peak))
            {
                Assert.InRange(peak, 0f, 1f);
            }

            var channels = new float[16];
            var written = meter.GetChannelPeaks(channels);
            Assert.InRange(written, 0, channels.Length);
            for (var i = 0; i < written; i++)
            {
                Assert.InRange(channels[i], 0f, 1f);
            }
        });
    }

    /// <summary>Disposing twice is safe and a disposed meter reports "no level".</summary>
    [Fact]
    public void DisposedMeterReportsNoLevel()
    {
        var meter = new AudioPeakMeter(() => new NoDeviceEnumerator());
        meter.Dispose();
        meter.Dispose();

        Assert.False(meter.TryGetPeak(out _));
        Assert.Equal(0, meter.GetChannelPeaks(new float[2]));
    }

    // The runtime maps E_NOTFOUND to COMException, the same type real Core Audio failures surface as.
    private static Exception NotFound() => Marshal.GetExceptionForHR(_notFoundHResult) ?? new InvalidOperationException();

    private sealed class NoDeviceEnumerator : IMMDeviceEnumerator
    {
        public int DefaultEndpointRequests { get; private set; }

        public void EnumAudioEndpoints(EDataFlow dataFlow, DEVICE_STATE dwStateMask, out IMMDeviceCollection ppDevices) =>
            throw NotFound();

        public void GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint)
        {
            DefaultEndpointRequests++;
            throw NotFound();
        }

        public void GetDevice(PCWSTR pwstrId, out IMMDevice ppDevice) =>
            throw NotFound();

        public void RegisterEndpointNotificationCallback(IMMNotificationClient pClient) { }
        public void UnregisterEndpointNotificationCallback(IMMNotificationClient pClient) { }
    }
}
