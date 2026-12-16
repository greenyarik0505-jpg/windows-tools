using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;

namespace WindowsTools.Interop;

/// <summary>
/// Reads the peak level of the default playback device (render endpoint, multimedia role) through
/// the Core Audio <c>IAudioMeterInformation</c> meter. No audio is captured; only the level the system
/// already computes for the volume mixer is read.
/// </summary>
/// <remarks>
/// <para>
/// The endpoint is acquired lazily on the first read, so creating the meter costs nothing until it is polled.
/// When the default playback device changes, the meter switches to the new device on the next read.
/// When there is no playback device (or the audio service is unavailable), reads return "no level" and
/// acquisition is retried at most every two seconds, so polling a machine without audio stays cheap.
/// </para>
/// <para>
/// Threading: all members are thread-safe (calls are serialized by an internal lock). Poll it from a background
/// MTA thread, such as the thread pool or a timer callback, about 30 times per second at most; do not poll it on the
/// UI thread. The MMDevice objects are free-threaded, and the COM objects are created on the thread of the first read.
/// </para>
/// </remarks>
public sealed class AudioPeakMeter : IDisposable
{
    private const long _retryIntervalMilliseconds = 2000;

    private readonly Lock _gate = new();
    private readonly Func<IMMDeviceEnumerator> _enumeratorFactory;
    private readonly DefaultDeviceWatcher _watcher = new();
    private IMMDeviceEnumerator? _enumerator;
    private IAudioMeterInformation? _meter;
    private float[] _channelBuffer = [];
    private long _nextAttemptTick;
    private bool _watcherRegistered;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioPeakMeter"/> class for the default playback device.
    /// </summary>
    public AudioPeakMeter()
        : this(static () => (IMMDeviceEnumerator)new MMDeviceEnumerator())
    {
    }

    internal AudioPeakMeter(Func<IMMDeviceEnumerator> enumeratorFactory)
    {
        _enumeratorFactory = enumeratorFactory;
    }

    /// <summary>
    /// Gets the peak sample value across all channels of the default playback device.
    /// </summary>
    /// <param name="peak">The peak in the range 0..1 recorded during the previous device period; 0 when unavailable.</param>
    /// <returns><c>true</c> if a level was read; <c>false</c> if there is no playback device or the meter is disposed.</returns>
    public bool TryGetPeak(out float peak)
    {
        peak = 0;
        lock (_gate)
        {
            var meter = AcquireMeter();
            if (meter is null)
            {
                return false;
            }

            try
            {
                meter.GetPeakValue(out var value);
                peak = Math.Clamp(value, 0f, 1f);
                return true;
            }
            catch (COMException)
            {
                // Typically AUDCLNT_E_DEVICE_INVALIDATED: the device was unplugged or disabled.
                ReleaseMeter();
                return false;
            }
        }
    }

    /// <summary>
    /// Gets the peak sample value of each channel of the default playback device.
    /// </summary>
    /// <param name="peaks">Destination for per-channel peaks in the range 0..1, in channel order.</param>
    /// <returns>
    /// The number of values written: the smaller of the device channel count and <paramref name="peaks"/> length;
    /// 0 if there is no playback device or the meter is disposed.
    /// </returns>
    public int GetChannelPeaks(Span<float> peaks)
    {
        lock (_gate)
        {
            var meter = AcquireMeter();
            if (meter is null)
            {
                return 0;
            }

            try
            {
                meter.GetMeteringChannelCount(out var channelCount);
                if (channelCount == 0)
                {
                    return 0;
                }

                if (_channelBuffer.Length != channelCount)
                {
                    _channelBuffer = new float[channelCount];
                }

                meter.GetChannelsPeakValues(channelCount, _channelBuffer);
                var written = Math.Min((int)channelCount, peaks.Length);
                for (var i = 0; i < written; i++)
                {
                    peaks[i] = Math.Clamp(_channelBuffer[i], 0f, 1f);
                }

                return written;
            }
            catch (COMException)
            {
                ReleaseMeter();
                return 0;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseMeter();
            if (_enumerator is not null)
            {
                if (_watcherRegistered)
                {
                    try
                    {
                        _enumerator.UnregisterEndpointNotificationCallback(_watcher);
                    }
                    catch (COMException)
                    {
                        // The audio service went away; there is nothing left to unregister from.
                    }
                }

                ReleaseComObject(_enumerator);
                _enumerator = null;
            }
        }
    }

    private static void ReleaseComObject(object comObject)
    {
        // Test doubles are plain managed objects; only real COM wrappers hold native references.
        if (Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }

    private unsafe IAudioMeterInformation? AcquireMeter()
    {
        if (_disposed)
        {
            return null;
        }

        if (_watcher.ConsumeDefaultChanged())
        {
            ReleaseMeter();
            _nextAttemptTick = 0;
        }

        if (_meter is not null)
        {
            return _meter;
        }

        if (Environment.TickCount64 < _nextAttemptTick)
        {
            return null;
        }

        try
        {
            _enumerator ??= _enumeratorFactory();
            if (!_watcherRegistered)
            {
                // Without notifications the meter still works, it just keeps the device it started with.
                try
                {
                    _enumerator.RegisterEndpointNotificationCallback(_watcher);
                    _watcherRegistered = true;
                }
                catch (COMException)
                {
                }
            }

            _enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
            try
            {
                var iid = typeof(IAudioMeterInformation).GUID;
                device.Activate(&iid, CLSCTX.CLSCTX_ALL, null, out var meter);
                _meter = (IAudioMeterInformation)meter;
                return _meter;
            }
            finally
            {
                ReleaseComObject(device);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            // E_NOTFOUND when there is no playback device; back off so polling does not throw 30 times a second.
            _nextAttemptTick = Environment.TickCount64 + _retryIntervalMilliseconds;
            return null;
        }
    }

    private void ReleaseMeter()
    {
        if (_meter is not null)
        {
            ReleaseComObject(_meter);
            _meter = null;
        }
    }

    /// <summary>
    /// Receives MMDevice notifications on a system thread; it only raises a flag so the callback returns at once.
    /// </summary>
    [ComVisible(true)]
    private sealed class DefaultDeviceWatcher : IMMNotificationClient
    {
        private int _defaultChanged;

        public bool ConsumeDefaultChanged() => Interlocked.Exchange(ref _defaultChanged, 0) != 0;

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId)
        {
            if (flow == EDataFlow.eRender && role == ERole.eMultimedia)
            {
                Volatile.Write(ref _defaultChanged, 1);
            }
        }

        public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState) { }
        public void OnDeviceAdded(PCWSTR pwstrDeviceId) { }
        public void OnDeviceRemoved(PCWSTR pwstrDeviceId) { }
        public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key) { }
    }
}
