using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace WindowsTools.Interop;

/// <summary>Managed WASAPI loopback capture stream reading mixed mono playback samples.</summary>
public interface IAudioLoopbackSession : IDisposable
{
    /// <summary>Gets the sample rate reported by the active audio render endpoint.</summary>
    int SampleRate { get; }

    /// <summary>Reads available mono float samples in [-1, 1] into <paramref name="destination"/> and returns the count written.</summary>
    int ReadMonoSamples(Span<float> destination);
}

/// <summary>Provides CsWin32-backed WASAPI loopback audio capture.</summary>
public static unsafe class AudioLoopbackInterop
{
    private static readonly Guid _ksDataFormatSubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private const uint _audclntBufferFlagsSilent = 0x2;
    private const ushort _waveFormatPcm = 1;
    private const ushort _waveFormatIeeeFloat = 3;
    private const ushort _waveFormatExtensible = 0xFFFE;

    /// <summary>
    /// Opens a shared-mode WASAPI loopback capture stream on the system default multimedia render endpoint,
    /// returning <see langword="null"/> if no output device is available.
    /// </summary>
    public static IAudioLoopbackSession? TryOpenDefaultOutputLoopback()
    {
        try
        {
            var clsid = typeof(MMDeviceEnumerator).GUID;
            var enumIid = typeof(IMMDeviceEnumerator).GUID;
            PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &enumIid, out var enumeratorObj).ThrowOnFailure();

            var enumerator = (IMMDeviceEnumerator)enumeratorObj;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);

            var clientIid = typeof(IAudioClient).GUID;
            device.Activate(&clientIid, CLSCTX.CLSCTX_ALL, null, out var clientObj);
            var client = (IAudioClient)clientObj;

            WAVEFORMATEX* mixFormat = null;
            try
            {
                client.GetMixFormat(out mixFormat);
                var sampleRate = (int)mixFormat->nSamplesPerSec;
                var channels = Math.Max(1, (int)mixFormat->nChannels);
                var bits = mixFormat->wBitsPerSample;
                var isFloat = IsFloatFormat(mixFormat);

                // 50 ms shared-mode buffer window (500_000 100-ns units).
                var emptyGuid = Guid.Empty;
                client.Initialize(
                    AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
                    PInvoke.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    500_000,
                    0,
                    mixFormat,
                    &emptyGuid);

                var captureIid = typeof(IAudioCaptureClient).GUID;
                client.GetService(&captureIid, out var capturePtr);
                try
                {
                    var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown((nint)capturePtr);
                    client.Start();
                    return new WasapiLoopbackSession(client, capture, sampleRate, channels, bits, isFloat);
                }
                finally
                {
                    if (capturePtr is not null)
                    {
                        Marshal.Release((nint)capturePtr);
                    }
                }
            }
            finally
            {
                if (mixFormat is not null)
                {
                    PInvoke.CoTaskMemFree(mixFormat);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsFloatFormat(WAVEFORMATEX* fmt)
    {
        if (fmt->wFormatTag == _waveFormatIeeeFloat)
        {
            return true;
        }

        if (fmt->wFormatTag == _waveFormatExtensible && fmt->cbSize >= 22)
        {
            var ext = (WAVEFORMATEXTENSIBLE*)fmt;
            return ext->SubFormat == _ksDataFormatSubtypeIeeeFloat;
        }

        return fmt->wFormatTag != _waveFormatPcm && fmt->wBitsPerSample == 32;
    }

    private sealed class WasapiLoopbackSession : IAudioLoopbackSession
    {
        private readonly IAudioClient _client;
        private readonly IAudioCaptureClient _capture;
        private readonly int _channels;
        private readonly ushort _bitsPerSample;
        private readonly bool _isFloat;
        private bool _disposed;

        public WasapiLoopbackSession(
            IAudioClient client,
            IAudioCaptureClient capture,
            int sampleRate,
            int channels,
            ushort bitsPerSample,
            bool isFloat)
        {
            _client = client;
            _capture = capture;
            SampleRate = sampleRate;
            _channels = channels;
            _bitsPerSample = bitsPerSample;
            _isFloat = isFloat;
        }

        public int SampleRate { get; }

        public int ReadMonoSamples(Span<float> destination)
        {
            if (_disposed || destination.IsEmpty)
            {
                return 0;
            }

            var written = 0;
            try
            {
                while (written < destination.Length)
                {
                    _capture.GetNextPacketSize(out var packetFrames);
                    if (packetFrames == 0)
                    {
                        break;
                    }

                    _capture.GetBuffer(out var dataPtr, out var numFrames, out var flags, out _, out _);
                    try
                    {
                        var silent = (flags & _audclntBufferFlagsSilent) != 0 || dataPtr is null;
                        var toCopy = Math.Min((int)numFrames, destination.Length - written);

                        if (silent)
                        {
                            destination.Slice(written, toCopy).Clear();
                        }
                        else if (_isFloat && _bitsPerSample == 32)
                        {
                            var src = (float*)dataPtr;
                            for (var f = 0; f < toCopy; f++)
                            {
                                var sum = 0f;
                                for (var c = 0; c < _channels; c++)
                                {
                                    sum += src[f * _channels + c];
                                }

                                destination[written + f] = sum / _channels;
                            }
                        }
                        else if (!_isFloat && _bitsPerSample == 16)
                        {
                            var src = (short*)dataPtr;
                            for (var f = 0; f < toCopy; f++)
                            {
                                var sum = 0f;
                                for (var c = 0; c < _channels; c++)
                                {
                                    sum += src[f * _channels + c] / 32768f;
                                }

                                destination[written + f] = sum / _channels;
                            }
                        }
                        else
                        {
                            destination.Slice(written, toCopy).Clear();
                        }

                        written += toCopy;
                    }
                    finally
                    {
                        _capture.ReleaseBuffer(numFrames);
                    }
                }
            }
            catch (COMException)
            {
                // Device invalidated/unplugged during playback; caller can reopen or stop cleanly.
            }

            return written;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _client.Stop();
            }
            catch (COMException)
            {
                // Ignore device-lost errors during shutdown.
            }
        }
    }
}
