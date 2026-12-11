using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hooks;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for <see cref="HookService"/> subscriber counting, dispatch isolation, and disposal.
/// </summary>
public sealed class HookServiceTests
{
    /// <summary>
    /// Verifies that a hook is installed with the first subscriber and removed with the last.
    /// </summary>
    [Fact]
    public void HooksAreInstalledOnFirstSubscriberAndUninstalledOnLast()
    {
        using var backend = new FakeHookBackend();
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        Assert.Equal(0, backend.KeyboardInstallCount);
        Assert.Equal(0, service.KeyboardSubscriberCount);

        var sub1 = service.SubscribeKeyboard(_ => { });
        Assert.Equal(1, backend.KeyboardInstallCount);
        Assert.True(backend.IsKeyboardInstalled);
        Assert.Equal(1, service.KeyboardSubscriberCount);

        var sub2 = service.SubscribeKeyboard(_ => { });
        Assert.Equal(1, backend.KeyboardInstallCount);
        Assert.Equal(2, service.KeyboardSubscriberCount);

        sub1.Dispose();
        Assert.True(backend.IsKeyboardInstalled);
        Assert.Equal(1, service.KeyboardSubscriberCount);

        sub2.Dispose();
        Assert.False(backend.IsKeyboardInstalled);
        Assert.Equal(0, service.KeyboardSubscriberCount);
    }

    /// <summary>
    /// Verifies that an exception from one subscriber does not prevent other subscribers from running.
    /// </summary>
    [Fact]
    public async Task FailingSubscriberDoesNotBreakOtherSubscribers()
    {
        using var backend = new FakeHookBackend();
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        var secondCalled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var sub1 = service.SubscribeKeyboard(_ => throw new InvalidOperationException("boom"));
        using var sub2 = service.SubscribeKeyboard(args => secondCalled.TrySetResult(args.VirtualKey));

        backend.EmitKeyboard(new KeyboardHookEvent(0x41, 0x1E, true, false, false));

        var receivedVk = await secondCalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0x41, receivedVk);
    }

    /// <summary>
    /// Verifies that disposing the service uninstalls every active hook.
    /// </summary>
    [Fact]
    public void DisposeUninstallsAllActiveHooks()
    {
        using var backend = new FakeHookBackend();
        var service = new HookService(backend, NullLogger<HookService>.Instance);

        service.SubscribeKeyboard(_ => { });
        service.SubscribeMouse(_ => { });
        service.SubscribeWinEvent(_ => { });

        Assert.True(backend.IsKeyboardInstalled);
        Assert.True(backend.IsMouseInstalled);
        Assert.True(backend.IsWinEventInstalled);

        service.Dispose();

        Assert.False(backend.IsKeyboardInstalled);
        Assert.False(backend.IsMouseInstalled);
        Assert.False(backend.IsWinEventInstalled);
    }

    /// <summary>
    /// Verifies that a failed install does not leave a subscriber behind and that a later subscribe retries.
    /// </summary>
    [Fact]
    public void FailedInstallDoesNotLeakSubscriber()
    {
        using var backend = new FakeHookBackend { FailNextKeyboardInstall = true };
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        Assert.Throws<InvalidOperationException>(() => service.SubscribeKeyboard(_ => { }));
        Assert.Equal(0, service.KeyboardSubscriberCount);
        Assert.False(backend.IsKeyboardInstalled);

        using var subscription = service.SubscribeKeyboard(_ => { });
        Assert.Equal(1, service.KeyboardSubscriberCount);
        Assert.True(backend.IsKeyboardInstalled);
        Assert.Equal(2, backend.KeyboardInstallCount);
    }

    /// <summary>
    /// Regression test: install/uninstall wait for the hook thread, which may be raising an event at the
    /// same moment. The service must not hold a lock that the event path also needs.
    /// </summary>
    [Fact]
    public async Task SubscribeAndDisposeDoNotDeadlockWithEventsFromHookThread()
    {
        using var backend = new ThreadAffineHookBackend();
        var service = new HookService(backend, NullLogger<HookService>.Instance);

        var work = Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                var subscription = service.SubscribeKeyboard(_ => { });
                subscription.Dispose();
            }

            service.SubscribeKeyboard(_ => { });
            service.Dispose();
        });

        await work.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(backend.EventsRaisedDuringInstall > 0);
        Assert.False(backend.IsKeyboardInstalled);
    }

    /// <summary>
    /// Verifies that an interceptor runs synchronously on the hook thread and can swallow an event.
    /// </summary>
    [Fact]
    public void InterceptorSwallowsEventSynchronously()
    {
        using var backend = new FakeHookBackend();
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        using var keyboard = service.SubscribeKeyboardInterception(args => args.VirtualKey == 0x41);
        using var mouse = service.SubscribeMouseInterception(args => args.Message == 0x201);

        var swallowedKey = new KeyboardHookEvent(0x41, 0x1E, true, false, false);
        var passedKey = new KeyboardHookEvent(0x42, 0x30, true, false, false);
        backend.EmitKeyboard(swallowedKey);
        backend.EmitKeyboard(passedKey);
        Assert.True(swallowedKey.Handled);
        Assert.False(passedKey.Handled);

        var swallowedClick = new MouseHookEvent(0x201, 10, 20, 0, false);
        var passedMove = new MouseHookEvent(0x200, 10, 20, 0, false);
        backend.EmitMouse(swallowedClick);
        backend.EmitMouse(passedMove);
        Assert.True(swallowedClick.Handled);
        Assert.False(passedMove.Handled);
    }

    /// <summary>
    /// Verifies that a throwing interceptor is isolated: later interceptors still run and the event is not
    /// swallowed by the failure itself.
    /// </summary>
    [Fact]
    public void FailingInterceptorDoesNotBreakOtherInterceptors()
    {
        using var backend = new FakeHookBackend();
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        var secondCalls = 0;
        using var failing = service.SubscribeKeyboardInterception(_ => throw new InvalidOperationException("boom"));
        using var second = service.SubscribeKeyboardInterception(args =>
        {
            secondCalls++;
            return args.VirtualKey == 0x41;
        });

        var swallowed = new KeyboardHookEvent(0x41, 0x1E, true, false, false);
        var passed = new KeyboardHookEvent(0x42, 0x30, true, false, false);
        backend.EmitKeyboard(swallowed);
        backend.EmitKeyboard(passed);

        Assert.Equal(2, secondCalls);
        Assert.True(swallowed.Handled);
        Assert.False(passed.Handled);
    }

    /// <summary>
    /// Verifies that interceptors share the hook reference count with observers and that disposing the
    /// last interceptor uninstalls the hook.
    /// </summary>
    [Fact]
    public void InterceptorKeepsHookInstalledUntilUnsubscribed()
    {
        using var backend = new FakeHookBackend();
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        var interceptor = service.SubscribeKeyboardInterception(_ => false);
        Assert.True(backend.IsKeyboardInstalled);
        Assert.Equal(1, service.KeyboardSubscriberCount);

        var observer = service.SubscribeKeyboard(_ => { });
        Assert.Equal(1, backend.KeyboardInstallCount);
        Assert.Equal(2, service.KeyboardSubscriberCount);

        observer.Dispose();
        Assert.True(backend.IsKeyboardInstalled);
        Assert.Equal(1, service.KeyboardSubscriberCount);

        interceptor.Dispose();
        Assert.False(backend.IsKeyboardInstalled);
        Assert.Equal(0, service.KeyboardSubscriberCount);

        var swallowed = new KeyboardHookEvent(0x41, 0x1E, true, false, false);
        backend.EmitKeyboard(swallowed);
        Assert.False(swallowed.Handled);
    }

    /// <summary>
    /// Verifies that a failed install does not leave an interceptor behind.
    /// </summary>
    [Fact]
    public void FailedInstallDoesNotLeakInterceptor()
    {
        using var backend = new FakeHookBackend { FailNextKeyboardInstall = true };
        using var service = new HookService(backend, NullLogger<HookService>.Instance);

        Assert.Throws<InvalidOperationException>(() => service.SubscribeKeyboardInterception(_ => true));
        Assert.Equal(0, service.KeyboardSubscriberCount);
        Assert.False(backend.IsKeyboardInstalled);
    }

    private sealed class FakeHookBackend : IHookBackend
    {
        public int KeyboardInstallCount { get; private set; }
        public bool IsKeyboardInstalled { get; private set; }
        public bool IsMouseInstalled { get; private set; }
        public bool IsWinEventInstalled { get; private set; }
        public bool FailNextKeyboardInstall { get; set; }

        public event Action<KeyboardHookEvent>? KeyboardEvent;
        public event Action<MouseHookEvent>? MouseEvent;
        public event Action<WinEventHookEvent>? WinEvent;

        public void InstallKeyboardHook()
        {
            KeyboardInstallCount++;
            if (FailNextKeyboardInstall)
            {
                FailNextKeyboardInstall = false;
                throw new InvalidOperationException("install failed");
            }

            IsKeyboardInstalled = true;
        }

        public void UninstallKeyboardHook() => IsKeyboardInstalled = false;

        public void InstallMouseHook() => IsMouseInstalled = true;

        public void UninstallMouseHook() => IsMouseInstalled = false;

        public void InstallWinEventHook() => IsWinEventInstalled = true;

        public void UninstallWinEventHook() => IsWinEventInstalled = false;

        public void EmitKeyboard(KeyboardHookEvent args) => KeyboardEvent?.Invoke(args);

        public void EmitMouse(MouseHookEvent args) => MouseEvent?.Invoke(args);

        public void EmitWinEvent(WinEventHookEvent args) => WinEvent?.Invoke(args);

        public void Dispose()
        {
            IsKeyboardInstalled = false;
            IsMouseInstalled = false;
            IsWinEventInstalled = false;
        }
    }

    /// <summary>
    /// Mimics the Win32 backend: install/uninstall run on a dedicated thread and the caller waits for them,
    /// while that thread raises a keyboard event inside every install and uninstall.
    /// </summary>
    private sealed class ThreadAffineHookBackend : IHookBackend
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = new();
        private readonly Thread _thread;
        private int _eventsRaised;

        public ThreadAffineHookBackend()
        {
            _thread = new Thread(() =>
            {
                foreach (var action in _work.GetConsumingEnumerable())
                {
                    action();
                }
            })
            {
                IsBackground = true,
            };
            _thread.Start();
        }

        public event Action<KeyboardHookEvent>? KeyboardEvent;
        public event Action<MouseHookEvent>? MouseEvent;
        public event Action<WinEventHookEvent>? WinEvent;

        public bool IsKeyboardInstalled { get; private set; }

        public int EventsRaisedDuringInstall => Volatile.Read(ref _eventsRaised);

        public void InstallKeyboardHook() => RunOnHookThread(() => IsKeyboardInstalled = true);

        public void UninstallKeyboardHook() => RunOnHookThread(() => IsKeyboardInstalled = false);

        public void InstallMouseHook() => RunOnHookThread(() => { });

        public void UninstallMouseHook() => RunOnHookThread(() => { });

        public void InstallWinEventHook() => RunOnHookThread(() => { });

        public void UninstallWinEventHook() => RunOnHookThread(() => { });

        public void Dispose() => _work.CompleteAdding();

        private void RunOnHookThread(Action action)
        {
            using var done = new ManualResetEventSlim();
            _work.Add(() =>
            {
                KeyboardEvent?.Invoke(new KeyboardHookEvent(0x41, 0x1E, true, false, false));
                MouseEvent?.Invoke(new MouseHookEvent(0x200, 0, 0, 0, false));
                WinEvent?.Invoke(new WinEventHookEvent(3, 0, 0, 0, 0, 0));
                Interlocked.Increment(ref _eventsRaised);
                action();
                done.Set();
            });

            if (!done.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Hook thread did not run the action: deadlock.");
            }
        }
    }
}
