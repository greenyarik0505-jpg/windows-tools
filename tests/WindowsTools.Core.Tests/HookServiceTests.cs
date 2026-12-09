using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hooks;
using Xunit;

namespace WindowsTools.Core.Tests;

public sealed class HookServiceTests
{
    [Fact]
    public void Hooks_AreInstalledOnFirstSubscriber_AndUninstalledOnLast()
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

    [Fact]
    public async Task FailingSubscriber_DoesNotBreakOtherSubscribers()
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

    [Fact]
    public void Dispose_UninstallsAllActiveHooks()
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

    private sealed class FakeHookBackend : IHookBackend
    {
        public int KeyboardInstallCount { get; private set; }
        public bool IsKeyboardInstalled { get; private set; }
        public bool IsMouseInstalled { get; private set; }
        public bool IsWinEventInstalled { get; private set; }

        public event Action<KeyboardHookEvent>? KeyboardEvent;
        public event Action<MouseHookEvent>? MouseEvent;
        public event Action<WinEventHookEvent>? WinEvent;

        public void InstallKeyboardHook()
        {
            KeyboardInstallCount++;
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
}
