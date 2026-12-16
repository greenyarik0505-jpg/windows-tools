using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace WindowsTools.Core.Hooks;

/// <summary>
/// Default implementation of <see cref="IHookService"/> with reference-counted hook lifetimes,
/// non-blocking channel dispatch, synchronous interception, and per-subscriber exception isolation.
/// </summary>
/// <remarks>
/// Backend install/uninstall calls are serialized by <c>_installGate</c>. The hook callbacks never
/// take that lock: they only read an immutable subscriber array. This matters because a real backend
/// marshals install/uninstall to its hook thread and waits for it, while that same thread raises the
/// callbacks; sharing a lock between the two paths would deadlock.
/// </remarks>
public sealed partial class HookService : IHookService, IAsyncDisposable, IDisposable
{
    private readonly IHookBackend _backend;
    private readonly ILogger<HookService> _logger;
    private readonly Channel<Action> _dispatchChannel;
    private readonly Task _dispatchTask;
    private readonly Lock _installGate = new();

    private readonly HookSlot<KeyboardHookEvent> _keyboard;
    private readonly HookSlot<MouseHookEvent> _mouse;
    private readonly HookSlot<WinEventHookEvent> _winEvent;
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="HookService"/>.
    /// </summary>
    /// <param name="backend">The platform hook backend.</param>
    /// <param name="logger">Logger instance.</param>
    public HookService(IHookBackend backend, ILogger<HookService> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _keyboard = new HookSlot<KeyboardHookEvent>(
            "keyboard",
            _backend.InstallKeyboardHook,
            _backend.UninstallKeyboardHook,
            static args => args.Handled,
            static (args, handled) => args.Handled = handled);
        _mouse = new HookSlot<MouseHookEvent>(
            "mouse",
            _backend.InstallMouseHook,
            _backend.UninstallMouseHook,
            static args => args.Handled,
            static (args, handled) => args.Handled = handled);
        _winEvent = new HookSlot<WinEventHookEvent>(
            "WinEvent",
            _backend.InstallWinEventHook,
            _backend.UninstallWinEventHook,
            static _ => false,
            static (_, _) => { });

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
    public int KeyboardSubscriberCount => _keyboard.SubscriberCount;

    /// <inheritdoc />
    public int MouseSubscriberCount => _mouse.SubscriberCount;

    /// <inheritdoc />
    public int WinEventSubscriberCount => _winEvent.SubscriberCount;

    /// <inheritdoc />
    public IDisposable SubscribeKeyboard(Action<KeyboardHookEvent> handler) => Subscribe(_keyboard, handler);

    /// <inheritdoc />
    public IDisposable SubscribeMouse(Action<MouseHookEvent> handler) => Subscribe(_mouse, handler);

    /// <inheritdoc />
    public IDisposable SubscribeWinEvent(Action<WinEventHookEvent> handler) => Subscribe(_winEvent, handler);

    /// <inheritdoc />
    public IDisposable SubscribeKeyboardInterception(Func<KeyboardHookEvent, bool> interceptor) =>
        SubscribeInterception(_keyboard, interceptor);

    /// <inheritdoc />
    public IDisposable SubscribeMouseInterception(Func<MouseHookEvent, bool> interceptor) =>
        SubscribeInterception(_mouse, interceptor);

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

    private Subscription Subscribe<TEvent>(HookSlot<TEvent> slot, Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_installGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInstalled(slot);
            slot.Observers = [.. slot.Observers, handler];
        }

        return new Subscription(() => Unsubscribe(slot, handler));
    }

    private Subscription SubscribeInterception<TEvent>(HookSlot<TEvent> slot, Func<TEvent, bool> interceptor)
    {
        ArgumentNullException.ThrowIfNull(interceptor);

        lock (_installGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureInstalled(slot);
            slot.Interceptors = [.. slot.Interceptors, interceptor];
        }

        return new Subscription(() => UnsubscribeInterception(slot, interceptor));
    }

    private void EnsureInstalled<TEvent>(HookSlot<TEvent> slot)
    {
        if (slot.IsInstalled)
        {
            return;
        }

        try
        {
            slot.Install();
        }
        catch (Exception ex)
        {
            // The handler is not added, so a failed install never leaves a phantom subscriber
            // that would keep the reference count above zero forever.
            LogInstallFailed(_logger, slot.Name, ex);
            throw;
        }

        slot.IsInstalled = true;
    }

    private void Unsubscribe<TEvent>(HookSlot<TEvent> slot, Action<TEvent> handler)
    {
        lock (_installGate)
        {
            if (_disposed)
            {
                return;
            }

            var current = slot.Observers;
            var index = Array.IndexOf(current, handler);
            if (index < 0)
            {
                return;
            }

            slot.Observers = RemoveAt(current, index);
            UninstallIfIdle(slot);
        }
    }

    private void UnsubscribeInterception<TEvent>(HookSlot<TEvent> slot, Func<TEvent, bool> interceptor)
    {
        lock (_installGate)
        {
            if (_disposed)
            {
                return;
            }

            var current = slot.Interceptors;
            var index = Array.IndexOf(current, interceptor);
            if (index < 0)
            {
                return;
            }

            slot.Interceptors = RemoveAt(current, index);
            UninstallIfIdle(slot);
        }
    }

    private void UninstallIfIdle<TEvent>(HookSlot<TEvent> slot)
    {
        if (slot.SubscriberCount == 0)
        {
            UninstallSlot(slot);
        }
    }

    private static T[] RemoveAt<T>(T[] source, int index)
    {
        var next = new T[source.Length - 1];
        Array.Copy(source, 0, next, 0, index);
        Array.Copy(source, index + 1, next, index, source.Length - index - 1);
        return next;
    }

    private void UninstallSlot<TEvent>(HookSlot<TEvent> slot)
    {
        if (!slot.IsInstalled)
        {
            return;
        }

        slot.IsInstalled = false;
        try
        {
            slot.Uninstall();
        }
        catch (Exception ex)
        {
            LogUninstallFailed(_logger, slot.Name, ex);
        }
    }

    private void OnKeyboardEvent(KeyboardHookEvent args) => EnqueueDispatch(_keyboard, args);

    private void OnMouseEvent(MouseHookEvent args) => EnqueueDispatch(_mouse, args);

    private void OnWinEvent(WinEventHookEvent args) => EnqueueDispatch(_winEvent, args);

    // Runs on the backend hook thread: must stay lock-free and return within milliseconds.
    private void EnqueueDispatch<TEvent>(HookSlot<TEvent> slot, TEvent args)
    {
        if (_disposed)
        {
            return;
        }

        // Interceptors decide synchronously whether the event reaches the application at all.
        foreach (var interceptor in slot.Interceptors)
        {
            try
            {
                if (interceptor(args))
                {
                    slot.SetHandled(args, true);
                    break;
                }
            }
            catch (Exception ex)
            {
                LogSubscriberFailed(_logger, interceptor.Target?.GetType().Name ?? "Static", ex);
            }
        }

        var snapshot = slot.Observers;
        if (snapshot.Length == 0)
        {
            return;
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
        lock (_installGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _backend.KeyboardEvent -= OnKeyboardEvent;
            _backend.MouseEvent -= OnMouseEvent;
            _backend.WinEvent -= OnWinEvent;

            _keyboard.Clear();
            _mouse.Clear();
            _winEvent.Clear();
            UninstallSlot(_keyboard);
            UninstallSlot(_mouse);
            UninstallSlot(_winEvent);

            _dispatchChannel.Writer.TryComplete();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Hook subscriber {SubscriberType} threw an exception.")]
    private static partial void LogSubscriberFailed(ILogger logger, string subscriberType, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to install the {HookKind} hook.")]
    private static partial void LogInstallFailed(ILogger logger, string hookKind, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to uninstall the {HookKind} hook.")]
    private static partial void LogUninstallFailed(ILogger logger, string hookKind, Exception exception);

    private sealed class HookSlot<TEvent>(
        string name,
        Action install,
        Action uninstall,
        Func<TEvent, bool> getHandled,
        Action<TEvent, bool> setHandled)
    {
        private Action<TEvent>[] _observers = [];
        private Func<TEvent, bool>[] _interceptors = [];

        public string Name { get; } = name;

        public Action Install { get; } = install;

        public Action Uninstall { get; } = uninstall;

        public Func<TEvent, bool> GetHandled { get; } = getHandled;

        public Action<TEvent, bool> SetHandled { get; } = setHandled;

        // Only touched under _installGate.
        public bool IsInstalled { get; set; }

        public int SubscriberCount => Observers.Length + Interceptors.Length;

        // Copy-on-write: written under _installGate, read lock-free by the hook thread.
        public Action<TEvent>[] Observers
        {
            get => Volatile.Read(ref _observers);
            set => Volatile.Write(ref _observers, value);
        }

        public Func<TEvent, bool>[] Interceptors
        {
            get => Volatile.Read(ref _interceptors);
            set => Volatile.Write(ref _interceptors, value);
        }

        public void Clear()
        {
            Observers = [];
            Interceptors = [];
        }
    }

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
