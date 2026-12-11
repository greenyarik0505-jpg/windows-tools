namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Polls an <see cref="IAudioLevelSource"/> on a background timer and hands the newest levels to the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Nothing runs until <see cref="Start"/>; <see cref="Stop"/> disposes the timer, so a stopped pump costs nothing.
/// </para>
/// <para>
/// Hand-offs are coalesced: at most one apply is queued on the UI thread at a time, and it always applies the newest
/// levels. If the UI thread is busy, intermediate readings are dropped instead of piling up.
/// </para>
/// </remarks>
public sealed class MusicBarsLevelPump : IDisposable
{
    /// <summary>
    /// Time between two reads of the source (about 30 per second).
    /// </summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(33);

    private readonly Lock _gate = new();
    private readonly IAudioLevelSource _source;
    private readonly Func<Action, bool> _enqueue;
    private readonly Action<float[]> _apply;
    private readonly TimeProvider _timeProvider;
    private readonly Action _applyOnUi;
    private readonly float[] _scratch;
    private readonly float[] _latest;
    private readonly float[] _applied;

    private ITimer? _timer;
    private long _startTimestamp;
    private int _generation;
    private int _latestGeneration = -1;
    private bool _running;
    private int _applyPending;
    private int _polling;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicBarsLevelPump"/> class.
    /// </summary>
    /// <param name="source">Level source; it is only called from the polling thread.</param>
    /// <param name="barCount">Number of bars.</param>
    /// <param name="enqueue">Queues work on the UI thread, such as <c>DispatcherQueue.TryEnqueue</c>; returns <c>false</c> if it could not.</param>
    /// <param name="apply">Applies levels on the UI thread. The array is reused; do not keep it.</param>
    /// <param name="timeProvider">Clock and timer; defaults to <see cref="TimeProvider.System"/>.</param>
    public MusicBarsLevelPump(
        IAudioLevelSource source,
        int barCount,
        Func<Action, bool> enqueue,
        Action<float[]> apply,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(barCount);
        ArgumentNullException.ThrowIfNull(enqueue);
        ArgumentNullException.ThrowIfNull(apply);

        _source = source;
        _enqueue = enqueue;
        _apply = apply;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _scratch = new float[barCount];
        _latest = new float[barCount];
        _applied = new float[barCount];
        _applyOnUi = ApplyOnUi;
    }

    /// <summary>
    /// Gets a value indicating whether the pump is polling.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <summary>
    /// Starts polling. Does nothing if already running.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _running = true;
            _generation++;
            _startTimestamp = _timeProvider.GetTimestamp();

            // An apply queued before a previous Stop may never run (for example, during shutdown); do not let it block this run.
            Volatile.Write(ref _applyPending, 0);
            _timer = _timeProvider.CreateTimer(static state => ((MusicBarsLevelPump)state!).Poll(), this, TimeSpan.Zero, PollInterval);
        }
    }

    /// <summary>
    /// Stops polling and drops any levels not applied yet. Does nothing if not running.
    /// </summary>
    public void Stop()
    {
        ITimer? timer;
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            _generation++;
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose() => Stop();

    /// <summary>
    /// Reads the source once and queues the newest levels for the UI thread. Called by the timer; overlapping calls are skipped.
    /// </summary>
    public void Poll()
    {
        if (Interlocked.CompareExchange(ref _polling, 1, 0) != 0)
        {
            return;
        }

        try
        {
            int generation;
            TimeSpan elapsed;
            lock (_gate)
            {
                if (!_running)
                {
                    return;
                }

                generation = _generation;
                elapsed = _timeProvider.GetElapsedTime(_startTimestamp);
            }

            // The source may talk to the audio stack; keep it outside the lock so Stop never waits on it.
            _source.GetLevels(elapsed, _scratch);

            lock (_gate)
            {
                if (generation != _generation)
                {
                    return;
                }

                _scratch.CopyTo(_latest, 0);
                _latestGeneration = generation;
            }

            if (Interlocked.Exchange(ref _applyPending, 1) == 0 && !_enqueue(_applyOnUi))
            {
                Volatile.Write(ref _applyPending, 0);
            }
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private void ApplyOnUi()
    {
        Volatile.Write(ref _applyPending, 0);
        lock (_gate)
        {
            if (!_running || _latestGeneration != _generation)
            {
                return;
            }

            _latest.CopyTo(_applied, 0);
        }

        _apply(_applied);
    }
}
