using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Modules.Clipboard;

namespace WindowsTools.Clipboard.Tests;

public sealed class ClipboardHistoryTests
{
    [Fact]
    public void ExcludedContent_IsNeverStored()
    {
        var store = new ClipboardHistoryStore();
        var backend = new FakeClipboardBackend();
        using var hotkeyBackend = new FakeHotkeyBackend();
        using var hotkeys = new HotkeyService(hotkeyBackend, NullLogger<HotkeyService>.Instance);
        var module = new ClipboardModule(hotkeys, backend, store, NullLogger<ClipboardModule>.Instance);

        module.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        backend.Emit("super-secret-password", isExcluded: true);
        backend.Emit("normal text", isExcluded: false);

        var items = store.Search();
        var single = Assert.Single(items);
        Assert.Equal("normal text", single.Text);
    }

    [Fact]
    public void Store_EnforcesMaxItems_AndPauseAndClear()
    {
        var store = new ClipboardHistoryStore(maxItems: 2);
        store.Add("one");
        store.Add("two");
        store.Add("three");

        var items = store.Search();
        Assert.Equal(2, items.Count);
        Assert.Equal("three", items[0].Text);
        Assert.Equal("two", items[1].Text);

        store.IsPaused = true;
        store.Add("paused");
        Assert.Equal(2, store.Search().Count);

        store.Clear();
        Assert.Empty(store.Search());
    }

    [Fact]
    public void Search_FiltersCaseInsensitively()
    {
        var store = new ClipboardHistoryStore();
        store.Add("Hello World");
        store.Add("Goodbye");

        var matches = store.Search("hello");
        var single = Assert.Single(matches);
        Assert.Equal("Hello World", single.Text);
    }

    private sealed class FakeClipboardBackend : IClipboardBackend
    {
        public event Action<ClipboardChangedEventArgs>? ClipboardChanged;
        public void StartListening() { }
        public void StopListening() { }
        public void PasteText(string text) { }
        public void Emit(string text, bool isExcluded) => ClipboardChanged?.Invoke(new ClipboardChangedEventArgs(text, isExcluded));
        public void Dispose() { }
    }

    private sealed class FakeHotkeyBackend : IHotkeyBackend
    {
        public event Action<int>? HotkeyPressed;
        public bool Register(int id, HotkeyModifiers modifiers, int virtualKey) => true;
        public bool Unregister(int id) => true;
        public void Dispose() { }
    }
}
