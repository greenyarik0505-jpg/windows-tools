using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace WindowsTools.Core.Hooks;

/// <summary>
/// Default implementation of <see cref="IHookService"/> with reference-counted hook lifetimes,
/// non-blocking channel dispatch, and per-subscriber exception isolation.
/// </summary>
public sealed partial class HookService : IHookService, IAsyncDisposable, IDisposable
{
    private readonly IHookBackend _backend;
    private readonly ILogger<HookService> _logger;
    private readonly Channel<Action> _dispatchChannel;
    private readonly Task _dispatchTask;
    private readonly Lock _gate = new();

    private readonly List<Action<KeyboardHookEvent>> _keyboardSubscribers = [];
    private readonly List<Action<MouseHookEvent>> _mouseSubscribers = [];
    private readonly List<Action<WinEventHookEvent>> _winEventSubscribers = [];
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="HookService"/>.
    /// </summary>
    /// <param name="backend">The platform hook backend.</param>
    /// <param name="logger">Logger instance.</param>
    public HookService(IHookBackend backend, ILogger<HookService> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _dispatchChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        _backend.KeyboardEvent += OnKeyboardEvent;
        _backend.MouseEvent += OnMouseEvent;
        _backend.WinEvent += OnWinEvent;

        _dispatchTask = Task.Run(ProcessQueueAsync);
    }

    /// <inheritdoc />
    public int KeyboardSubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _keyboardSubscribers.Count;
            }
        }
    }

    /// <inheritdoc />
    public int MouseSubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _mouseSubscribers.Count;
            }
        }
    }

    /// <inheritdoc />
    public int WinEventSubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _winEventSubscribers.Count;
            }
        }
    }

    /// <inheritdoc />
    public IDisposable SubscribeKeyboard(Action<KeyboardHookEvent> handler) =>
        Subscribe(_keyboardSubscribers, handler, _backend.InstallKeyboardHook, _backend.UninstallKeyboardHook);

    /// <inheritdoc />
    public IDisposable SubscribeMouse(Action<MouseHookEvent> handler) =>
        Subscribe(_mouseSubscribers, handler, _backend.InstallMouseHook, _backend.UninstallMouseHook);

    /// <inheritdoc />
    public IDisposable SubscribeWinEvent(Action<WinEventHookEvent> handler) =>
        Subscribe(_winEventSubscribers, handler, _backend.InstallWinEventHook, _backend.UninstallWinEventHook);

    /// <inheritdoc />
    public void Dispose()
    {
        DisposeCore();
        _dispatchTask.GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        DisposeCore();
        await _dispatchTask.ConfigureAwait(false);
    }

    private Subscription Subscribe<TEvent>(
        List<Action<TEvent>> subscribers,
        Action<TEvent> handler,
        Action installHook,
        Action uninstallHook)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var shouldInstall = subscribers.Count == 0;
            subscribers.Add(handler);
            if (shouldInstall)
            {
                installHook();
            }
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (subscribers.Remove(handler) && subscribers.Count == 0)
                {
                    uninstallHook();
                }
            }
        });
    }

    private void OnKeyboardEvent(KeyboardHookEvent args) =>
        EnqueueDispatch(_keyboardSubscribers, args);

    private void OnMouseEvent(MouseHookEvent args) =>
        EnqueueDispatch(_mouseSubscribers, args);

    private void OnWinEvent(WinEventHookEvent args) =>
        EnqueueDispatch(_winEventSubscribers, args);

    private void EnqueueDispatch<TEvent>(List<Action<TEvent>> subscribers, TEvent args)
    {
        Action<TEvent>[] snapshot;
        lock (_gate)
        {
            if (_disposed || subscribers.Count == 0)
            {
                return;
            }

            snapshot = [.. subscribers];
        }

        _dispatchChannel.Writer.TryWrite(() =>
        {
            foreach (var subscriber in snapshot)
            {
                try
                {
                    subscriber(args);
                }
                catch (Exception ex)
                {
                    LogSubscriberFailed(_logger, subscriber.Target?.GetType().Name ?? "Static", ex);
                }
            }
        });
    }

    private async Task ProcessQueueAsync()
    {
        await foreach (var workItem in _dispatchChannel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            workItem();
        }
    }

    private void DisposeCore()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _backend.KeyboardEvent -= OnKeyboardEvent;
            _backend.MouseEvent -= OnMouseEvent;
            _backend.WinEvent -= OnWinEvent;

            if (_keyboardSubscribers.Count > 0)
            {
                _keyboardSubscribers.Clear();
                _backend.UninstallKeyboardHook();
            }

            if (_mouseSubscribers.Count > 0)
            {
                _mouseSubscribers.Clear();
                _backend.UninstallMouseHook();
            }

            if (_winEventSubscribers.Count > 0)
            {
                _winEventSubscribers.Clear();
                _backend.UninstallWinEventHook();
            }

            _dispatchChannel.Writer.TryComplete();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Hook subscriber {SubscriberType} threw an exception.")]
    private static partial void LogSubscriberFailed(ILogger logger, string subscriberType, Exception exception);

    private sealed class Subscription(Action onDispose) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onDispose();
            }
        }
    }
}
