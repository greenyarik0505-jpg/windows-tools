using System.Collections.Concurrent;
using Windows.Win32;
using Windows.Win32.System.Power;

namespace WindowsTools.Interop;

/// <summary>
/// Abstraction over Win32 thread execution state for keeping the system and display awake.
/// </summary>
public interface IPowerExecutionInterop
{
    /// <summary>
    /// Prevents the system from entering sleep, and optionally prevents the display from turning off.
    /// </summary>
    /// <param name="keepDisplayOn">Whether to also keep the display awake.</param>
    /// <returns><c>true</c> if the execution state was updated successfully.</returns>
    bool PreventSleep(bool keepDisplayOn);

    /// <summary>
    /// Restores the default thread execution state, allowing normal sleep behavior.
    /// </summary>
    /// <returns><c>true</c> if the execution state was restored successfully.</returns>
    bool RestoreDefault();
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IPowerExecutionInterop"/>.
/// </summary>
/// <remarks>
/// <c>SetThreadExecutionState</c> is per thread: the state belongs to the calling thread, is cleared only from
/// that thread and resets when the thread exits. Callers (UI thread, thread pool, timer callbacks) differ, so every
/// call is marshalled to one dedicated thread that lives only while keep-awake is active.
/// </remarks>
public sealed class PowerExecutionInterop : IPowerExecutionInterop, IDisposable
{
    private readonly Lock _gate = new();
    private BlockingCollection<WorkItem>? _queue;
    private Thread? _thread;

    /// <summary>
    /// Gets a value indicating whether the dedicated execution-state thread is running.
    /// </summary>
    public bool IsOwnerThreadRunning
    {
        get
        {
            lock (_gate)
            {
                return _thread is not null;
            }
        }
    }

    /// <inheritdoc />
    public bool PreventSleep(bool keepDisplayOn)
    {
        var flags = EXECUTION_STATE.ES_CONTINUOUS | EXECUTION_STATE.ES_SYSTEM_REQUIRED;
        if (keepDisplayOn)
        {
            flags |= EXECUTION_STATE.ES_DISPLAY_REQUIRED;
        }

        lock (_gate)
        {
            if (_queue is null)
            {
                var queue = new BlockingCollection<WorkItem>();
                var thread = new Thread(() => Pump(queue))
                {
                    IsBackground = true,
                    Name = "WindowsTools keep-awake",
                };
                thread.Start();
                _queue = queue;
                _thread = thread;
            }

            return Post(_queue, flags);
        }
    }

    /// <inheritdoc />
    public bool RestoreDefault()
    {
        BlockingCollection<WorkItem>? queue;
        Thread? thread;
        lock (_gate)
        {
            queue = _queue;
            thread = _thread;
            _queue = null;
            _thread = null;
        }

        if (queue is null || thread is null)
        {
            return true;
        }

        var restored = Post(queue, EXECUTION_STATE.ES_CONTINUOUS);
        queue.CompleteAdding();
        thread.Join();
        queue.Dispose();
        return restored;
    }

    /// <inheritdoc />
    public void Dispose() => RestoreDefault();

    private static bool Post(BlockingCollection<WorkItem> queue, EXECUTION_STATE flags)
    {
        var item = new WorkItem(flags);
        queue.Add(item);
        return item.Completion.Task.GetAwaiter().GetResult();
    }

    private static void Pump(BlockingCollection<WorkItem> queue)
    {
        foreach (var item in queue.GetConsumingEnumerable())
        {
            item.Completion.SetResult(PInvoke.SetThreadExecutionState(item.Flags) != 0);
        }
    }

    private sealed class WorkItem(EXECUTION_STATE flags)
    {
        public EXECUTION_STATE Flags { get; } = flags;

        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
