using WindowsTools.Core.Hooks;
using WindowsTools.Modules.Tools.CleaningMode;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class CleaningModeControllerTests
{
    [Fact]
    public void EnableAndDisableTogglesStateAndRejectsNonPositiveDuration()
    {
        var hooks = new FakeHookService();
        using var controller = new CleaningModeController(hooks);
        Assert.False(controller.IsActive);

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.Enable(TimeSpan.Zero));

        controller.Enable(TimeSpan.FromSeconds(30));
        Assert.True(controller.IsActive);
        Assert.True(hooks.InterceptsKeyboard);
        Assert.True(hooks.InterceptsMouse);

        controller.Disable();
        Assert.False(controller.IsActive);
        Assert.False(hooks.InterceptsKeyboard);
        Assert.False(hooks.InterceptsMouse);
    }

    [Fact]
    public async Task EnableDisablesAutomaticallyAfterTimeoutAndRaisesStateChangeAsync()
    {
        var hooks = new FakeHookService();
        using var controller = new CleaningModeController(hooks);
        var activeStates = new List<bool>();
        controller.StateChanged += (_, active) => activeStates.Add(active);

        controller.Enable(TimeSpan.FromMilliseconds(50));

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (controller.IsActive && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.False(controller.IsActive);
        Assert.Equal([true, false], activeStates);
        Assert.False(hooks.InterceptsKeyboard);
        Assert.False(hooks.InterceptsMouse);
    }

    [Fact]
    public async Task HoldingUnlockCombinationDisablesCleaningModeAsync()
    {
        var hooks = new FakeHookService();
        using var controller = new CleaningModeController(hooks)
        {
            UnlockHoldDuration = TimeSpan.FromMilliseconds(40)
        };

        controller.Enable(TimeSpan.FromSeconds(30));
        hooks.RaiseKey(0x11, isKeyDown: true);
        hooks.RaiseKey(0x12, isKeyDown: true);
        hooks.RaiseKey(0x10, isKeyDown: true);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (controller.IsActive && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.False(controller.IsActive);
        Assert.False(hooks.InterceptsKeyboard);
    }

    private sealed class FakeHookService : IHookService
    {
        private Func<KeyboardHookEvent, bool>? _keyboardInterceptor;
        private Func<MouseHookEvent, bool>? _mouseInterceptor;

        public int KeyboardSubscriberCount => _keyboardInterceptor is null ? 0 : 1;

        public int MouseSubscriberCount => _mouseInterceptor is null ? 0 : 1;

        public int WinEventSubscriberCount => 0;

        public bool InterceptsKeyboard => _keyboardInterceptor is not null;

        public bool InterceptsMouse => _mouseInterceptor is not null;

        public IDisposable SubscribeKeyboard(Action<KeyboardHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeMouse(Action<MouseHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeWinEvent(Action<WinEventHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeKeyboardInterception(Func<KeyboardHookEvent, bool> interceptor)
        {
            _keyboardInterceptor = interceptor;
            return new ActionDisposable(() => _keyboardInterceptor = null);
        }

        public IDisposable SubscribeMouseInterception(Func<MouseHookEvent, bool> interceptor)
        {
            _mouseInterceptor = interceptor;
            return new ActionDisposable(() => _mouseInterceptor = null);
        }

        public void RaiseKey(int virtualKey, bool isKeyDown)
        {
            var interceptor = _keyboardInterceptor;
            Assert.NotNull(interceptor);
            var handled = interceptor(new KeyboardHookEvent(virtualKey, 0, isKeyDown, false, false));
            Assert.True(handled);
        }

        private sealed class EmptyDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }

        private sealed class ActionDisposable(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
