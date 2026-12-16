using Windows.Win32;
using Windows.Win32.UI.Magnification;

namespace WindowsTools.Interop;

/// <summary>
/// Multiplies the colour of everything on screen by a gain, using the documented full-screen colour effect of the
/// Magnification API. On an HDR display a gain above 1 lifts SDR content above the SDR white level.
/// </summary>
/// <remarks>
/// The effect belongs to this process: Windows drops it when the process exits, including after a crash, so a boost
/// can never stay stuck on screen.
/// </remarks>
public interface IScreenColorGainInterop
{
    /// <summary>
    /// Applies <paramref name="gain"/> to the red, green and blue channels of the whole desktop.
    /// </summary>
    /// <param name="gain">Gain from <see cref="ScreenColorGainInterop.MinimumGain"/> to <see cref="ScreenColorGainInterop.MaximumGain"/>.</param>
    /// <returns>
    /// <c>true</c> if the effect was applied; <c>false</c> if the Magnification API is unavailable or another colour
    /// effect (for example Windows colour filters or Magnifier colour inversion) is already active.
    /// </returns>
    bool TryApplyGain(float gain);

    /// <summary>
    /// Restores the original colours and releases the Magnification API. Safe to call at any time and repeatedly.
    /// </summary>
    void Reset();
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IScreenColorGainInterop"/> using <c>MagSetFullscreenColorEffect</c>.
/// </summary>
/// <remarks>
/// The Magnification API only accepts calls from the thread that called <c>MagInitialize</c> (calls from any other
/// thread fail, which would make a reset silently do nothing). All calls therefore run on one dedicated thread that
/// exists only while a boost is applied.
/// </remarks>
public sealed class ScreenColorGainInterop : IScreenColorGainInterop, IDisposable
{
    /// <summary>Lowest accepted gain (no change).</summary>
    public const float MinimumGain = 1f;

    /// <summary>Highest accepted gain; higher values only clip highlights.</summary>
    public const float MaximumGain = 4f;

    private const int _matrixSize = 5;

    private readonly Lock _gate = new();
    private MagnificationThread? _thread;

    /// <inheritdoc />
    public bool TryApplyGain(float gain)
    {
        if (!float.IsFinite(gain) || gain < MinimumGain || gain > MaximumGain)
        {
            throw new ArgumentOutOfRangeException(nameof(gain), gain, "Gain must be between 1 and 4.");
        }

        lock (_gate)
        {
            if (_thread is null)
            {
                var thread = new MagnificationThread();
                if (!thread.Invoke(InitializeIfUnused))
                {
                    thread.Dispose();
                    return false;
                }

                _thread = thread;
            }

            var effect = CreateGainEffect(gain);
            return _thread.Invoke(() => (bool)PInvoke.MagSetFullscreenColorEffect(in effect));
        }
    }

    /// <inheritdoc />
    public void Reset()
    {
        lock (_gate)
        {
            if (_thread is null)
            {
                return;
            }

            _thread.Invoke(() =>
            {
                var identity = CreateGainEffect(MinimumGain);
                _ = PInvoke.MagSetFullscreenColorEffect(in identity);
                _ = PInvoke.MagUninitialize();
                return true;
            });
            _thread.Dispose();
            _thread = null;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Reset();

    /// <summary>
    /// Builds a 5x5 colour matrix that scales red, green and blue by <paramref name="gain"/> and keeps alpha.
    /// </summary>
    internal static MAGCOLOREFFECT CreateGainEffect(float gain)
    {
        var effect = default(MAGCOLOREFFECT);
        var matrix = effect.transform.AsSpan();
        matrix[0] = gain;
        matrix[6] = gain;
        matrix[12] = gain;
        matrix[18] = 1f;
        matrix[24] = 1f;
        return effect;
    }

    /// <summary>
    /// Returns whether a colour matrix leaves colours unchanged.
    /// </summary>
    internal static bool IsIdentity(MAGCOLOREFFECT effect)
    {
        var matrix = effect.transform.AsSpan();
        for (var row = 0; row < _matrixSize; row++)
        {
            for (var column = 0; column < _matrixSize; column++)
            {
                var expected = row == column ? 1f : 0f;
                if (Math.Abs(matrix[(row * _matrixSize) + column] - expected) > 0.0001f)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool InitializeIfUnused()
    {
        if (!PInvoke.MagInitialize())
        {
            return false;
        }

        // Do not overwrite a colour effect that is already active, and do not wipe it later in Reset.
        if (PInvoke.MagGetFullscreenColorEffect(out var current) && IsIdentity(current))
        {
            return true;
        }

        _ = PInvoke.MagUninitialize();
        return false;
    }

    /// <summary>
    /// A background thread that runs Magnification API calls one at a time until disposed.
    /// </summary>
    private sealed class MagnificationThread : IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = [];
        private readonly Thread _thread;

        public MagnificationThread()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "WindowsTools screen colour gain" };
            _thread.Start();
        }

        public bool Invoke(Func<bool> call)
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _work.Add(() =>
            {
                try
                {
                    result.SetResult(call());
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    result.SetException(ex);
                }
            });

            return result.Task.GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            _work.CompleteAdding();
            _thread.Join();
            _work.Dispose();
        }

        private void Run()
        {
            foreach (var work in _work.GetConsumingEnumerable())
            {
                work();
            }
        }
    }
}
