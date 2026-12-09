using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hooks;
using WindowsTools.Modules.Switcher;

namespace WindowsTools.Switcher.Tests;

public sealed class SwitcherTests
{
    [Fact]
    public void FilterAltTabWindows_ExcludesHiddenToolCloakedAndUntitled()
    {
        var items = new[]
        {
            new SwitcherWindowItem(1, "Visual Studio", "devenv", true, false, false, false),
            new SwitcherWindowItem(2, "Hidden", "app", false, false, false, false),
            new SwitcherWindowItem(3, "Tooltip", "app", true, true, false, false),
            new SwitcherWindowItem(4, "Cloaked UWP", "app", true, false, true, false),
            new SwitcherWindowItem(5, "   ", "app", true, false, false, false),
        };

        var filtered = WindowFilter.FilterAltTabWindows(items);

        var single = Assert.Single(filtered);
        Assert.Equal((nint)1, single.Hwnd);
    }

    [Fact]
    public void Search_MatchesTitleOrProcessNameCaseInsensitively()
    {
        var items = new[]
        {
            new SwitcherWindowItem(1, "README.md - VS Code", "Code", true, false, false, false),
            new SwitcherWindowItem(2, "Terminal", "WindowsTerminal", true, false, false, false),
        };

        var byTitle = WindowFilter.Search(items, "readme");
        var byProcess = WindowFilter.Search(items, "terminal");

        Assert.Single(byTitle);
        Assert.Equal((nint)1, byTitle[0].Hwnd);
        Assert.Single(byProcess);
        Assert.Equal((nint)2, byProcess[0].Hwnd);
    }

    [Fact]
    public async Task StopAsync_UnsubscribesKeyboardHook()
    {
        using var hookBackend = new FakeHookBackend();
        using var hookService = new HookService(hookBackend, NullLogger<HookService>.Instance);
        var switcherBackend = new FakeSwitcherBackend();
        var module = new SwitcherModule(hookService, switcherBackend, NullLogger<SwitcherModule>.Instance);

        await module.StartAsync(CancellationToken.None);
        Assert.Equal(1, hookService.KeyboardSubscriberCount);

        await module.StopAsync(CancellationToken.None);
        Assert.Equal(0, hookService.KeyboardSubscriberCount);
    }

    private sealed class FakeHookBackend : IHookBackend
    {
        public event Action<KeyboardHookEventArgs>? KeyboardEvent;
        public event Action<MouseHookEventArgs>? MouseEvent;
        public event Action<WinEventHookEventArgs>? WinEvent;
        public void InstallKeyboardHook() { }
        public void UninstallKeyboardHook() { }
        public void InstallMouseHook() { }
        public void UninstallMouseHook() { }
        public void InstallWinEventHook() { }
        public void UninstallWinEventHook() { }
        public void Dispose() { }
    }

    private sealed class FakeSwitcherBackend : ISwitcherBackend
    {
        public IReadOnlyList<SwitcherWindowItem> EnumerateWindows() => [];
        public void ActivateWindow(nint hwnd) { }
    }
}
