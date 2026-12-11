namespace WindowsTools.Modules.Display.Brightness;

/// <summary>
/// Sends only the newest value while a previous send is still running.
/// </summary>
/// <remarks>
/// A slider fires dozens of changes per second, but a DDC/CI write takes ~50 ms. Queueing every value would make the
/// monitor lag far behind the slider; this keeps at most one write in flight and then sends the latest value.
/// </remarks>
public sealed class LatestValueSender
{
    private readonly Func<int, Task> _send;
    private readonly Lock _gate = new();
    private int? _pending;
    private bool _running;
    private Task _pump = Task.CompletedTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="LatestValueSender"/> class.
    /// </summary>
    /// <param name="send">Sends one value. Exceptions are swallowed so one failed write does not stop later ones.</param>
    public LatestValueSender(Func<int, Task> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
    }

    /// <summary>
    /// Gets a task that completes when every posted value has been handled.
    /// </summary>
    public Task Idle
    {
        get
        {
            lock (_gate)
            {
                return _pump;
            }
        }
    }

    /// <summary>
    /// Posts a value; it replaces any value that has not been sent yet.
    /// </summary>
    public void Post(int value)
    {
        lock (_gate)
        {
            _pending = value;
            if (!_running)
            {
                _running = true;
                _pump = PumpAsync();
            }
        }
    }

    private async Task PumpAsync()
    {
        // Leave the caller (the UI thread) before the first send.
        await Task.Yield();
        while (true)
        {
            int value;
            lock (_gate)
            {
                if (_pending is not { } next)
                {
                    // Cleared under the lock so a Post racing with this exit starts a new pump.
                    _running = false;
                    return;
                }

                value = next;
                _pending = null;
            }

            try
            {
                await _send(value).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The sender reports failures itself; a failed write must not block the next one.
            }
        }
    }
}
