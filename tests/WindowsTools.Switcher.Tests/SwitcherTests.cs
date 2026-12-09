using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hooks;
using WindowsTools.Modules.Switcher;
using Xunit;

namespace WindowsTools.Switcher.Tests;

/// <summary>
/// Tests for Switcher.
/// </summary>
public sealed class SwitcherTests
{
    /// <summary>
    /// Verifies: Filter alt tab windows excludes hidden tool cloaked and untitled.
    /// </summary>
    [Fact]
    public void FilterAltTabWindowsExcludesHiddenToolCloakedAndUntitled()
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

    /// <summary>
    /// Verifies: Search matches title or process name case insensitively.
    /// </summary>
    [Fact]
    public void SearchMatchesTitleOrProcessNameCaseInsensitively()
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

    /// <summary>
    /// Verifies: Stop async unsubscribes keyboard hook.
    /// </summary>
    [Fact]
    public async Task StopAsyncUnsubscribesKeyboardHook()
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
        public event Action<KeyboardHookEvent>? KeyboardEvent
        {
            add { }
            remove { }
        }

        public event Action<MouseHookEvent>? MouseEvent
        {
            add { }
            remove { }
        }

        public event Action<WinEventHookEvent>? WinEvent
        {
            add { }
            remove { }
        }


        public void InstallKeyboardHook() { }
        public void UninstallKeyboardHook() { }
        public void InstallMouseHook() { }
        public void UninstallMouseHook() { }
        public void InstallWinEventHook() { }
        public void UninstallWinEventHook() { }
        public void Dispose() { }
    }

    /// <summary>
    /// Verifies: Alt tab then alt release activates previous window for any alt key.
    /// </summary>
    [Theory]
    [InlineData(0x12)]
    [InlineData(0xA4)]
    [InlineData(0xA5)]
    public void AltTabThenAltReleaseActivatesPreviousWindowForAnyAltKey(int altKey)
    {
        var backend = new FakeSwitcherBackend(3);
        var module = CreateModule(backend);

        module.OnKeyboardEvent(Key(altKey, down: true));
        module.OnKeyboardEvent(Key(0x09, down: true));
        module.OnKeyboardEvent(Key(altKey, down: false));

        Assert.Equal((nint)2, backend.Activated);
        Assert.Empty(module.CurrentItems);
    }

    /// <summary>
    /// Verifies: Shift alt tab moves selection backward.
    /// </summary>
    [Fact]
    public void ShiftAltTabMovesSelectionBackward()
    {
        var backend = new FakeSwitcherBackend(3);
        var module = CreateModule(backend);

        module.OnKeyboardEvent(Key(0xA4, down: true));
        module.OnKeyboardEvent(Key(0x09, down: true));
        module.OnKeyboardEvent(Key(0x09, down: true));
        Assert.Equal(2, module.SelectedIndex);

        module.OnKeyboardEvent(Key(0xA0, down: true));
        module.OnKeyboardEvent(Key(0x09, down: true));
        Assert.Equal(1, module.SelectedIndex);
    }

    /// <summary>
    /// Verifies: Escape cancels switch without activating a window.
    /// </summary>
    [Fact]
    public void EscapeCancelsSwitchWithoutActivatingAWindow()
    {
        var backend = new FakeSwitcherBackend(3);
        var module = CreateModule(backend);

        module.OnKeyboardEvent(Key(0xA4, down: true));
        module.OnKeyboardEvent(Key(0x09, down: true));
        module.OnKeyboardEvent(Key(0x1B, down: true));
        module.OnKeyboardEvent(Key(0xA4, down: false));

        Assert.Null(backend.Activated);
    }

    private static SwitcherModule CreateModule(FakeSwitcherBackend backend)
    {
        var hookService = new HookService(new FakeHookBackend(), NullLogger<HookService>.Instance);
        return new SwitcherModule(hookService, backend, NullLogger<SwitcherModule>.Instance);
    }

    private static KeyboardHookEvent Key(int vk, bool down) => new(vk, 0, down, false, false);

    private sealed class FakeSwitcherBackend(int windowCount = 0) : ISwitcherBackend
    {
        public nint? Activated { get; private set; }

        public IReadOnlyList<SwitcherWindowItem> EnumerateWindows() =>
            [.. Enumerable.Range(1, windowCount).Select(i => new SwitcherWindowItem(i, "Window " + i, "app", true, false, false, false))];

        public void ActivateWindow(nint hwnd) => Activated = hwnd;
    }
}
