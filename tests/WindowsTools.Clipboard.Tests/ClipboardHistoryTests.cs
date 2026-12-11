using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Modules.Clipboard;
using Xunit;

namespace WindowsTools.Clipboard.Tests;

/// <summary>
/// Tests for ClipboardHistory.
/// </summary>
public sealed class ClipboardHistoryTests
{
    /// <summary>
    /// Verifies: Excluded content is never stored.
    /// </summary>
    [Fact]
    public async Task ExcludedContentIsNeverStored()
    {
        var store = new ClipboardHistoryStore();
        var backend = new FakeClipboardBackend();
        using var hotkeyBackend = new FakeHotkeyBackend();
        using var hotkeys = new HotkeyService(hotkeyBackend, NullLogger<HotkeyService>.Instance);
        var module = new ClipboardModule(hotkeys, backend, store, NullLogger<ClipboardModule>.Instance);

        await module.StartAsync(CancellationToken.None);
        backend.Emit("super-secret-password", new ClipboardPrivacyFormats(ExcludeFromMonitorProcessing: true));
        backend.Emit("normal text", ClipboardPrivacyFormats.None);

        var items = store.Search();
        var single = Assert.Single(items);
        Assert.Equal("normal text", single.Text);
    }

    /// <summary>
    /// Verifies: Store enforces max items and pause and clear.
    /// </summary>
    [Fact]
    public void StoreEnforcesMaxItemsAndPauseAndClear()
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

    /// <summary>
    /// Verifies: Search filters case insensitively.
    /// </summary>
    [Fact]
    public void SearchFiltersCaseInsensitively()
    {
        var store = new ClipboardHistoryStore();
        store.Add("Hello World");
        store.Add("Goodbye");

        var matches = store.Search("hello");
        var single = Assert.Single(matches);
        Assert.Equal("Hello World", single.Text);
    }

    /// <summary>
    /// Verifies: Each privacy format keeps content out of history.
    /// </summary>
    [Theory]
    [InlineData(true, null, null)]
    [InlineData(false, 0u, null)]
    [InlineData(false, null, 0u)]
    public async Task EachPrivacyFormatKeepsContentOutOfHistory(bool excludeFromMonitor, uint? canIncludeInHistory, uint? canUploadToCloud)
    {
        var store = new ClipboardHistoryStore();
        var backend = new FakeClipboardBackend();
        var module = CreateModule(backend, store);

        await module.StartAsync(CancellationToken.None);
        backend.Emit("secret", new ClipboardPrivacyFormats(excludeFromMonitor, canIncludeInHistory, canUploadToCloud));

        Assert.Empty(store.Search());
    }

    /// <summary>
    /// Verifies: Privacy formats with allow values are stored.
    /// </summary>
    [Fact]
    public async Task PrivacyFormatsWithAllowValuesAreStored()
    {
        var store = new ClipboardHistoryStore();
        var backend = new FakeClipboardBackend();
        var module = CreateModule(backend, store);

        await module.StartAsync(CancellationToken.None);
        backend.Emit("public", new ClipboardPrivacyFormats(false, 1u, 1u));

        Assert.Single(store.Search());
    }

    /// <summary>
    /// Verifies: Changes during plain text paste are not recorded.
    /// </summary>
    [Fact]
    public async Task ChangesDuringPlainTextPasteAreNotRecorded()
    {
        var store = new ClipboardHistoryStore();
        var backend = new FakeClipboardBackend();
        var gate = new TaskCompletionSource();
        var pasteBackend = new EmittingPasteBackend(backend);
        var paste = new PlainTextPasteService(pasteBackend, delay: (_, _) => gate.Task);
        var module = CreateModule(backend, store, paste);
        await module.StartAsync(CancellationToken.None);

        var pasting = paste.PasteAsPlainTextAsync();
        gate.SetResult();
        await pasting;

        Assert.Empty(store.Search());
    }

    private static ClipboardModule CreateModule(
        FakeClipboardBackend backend,
        ClipboardHistoryStore store,
        PlainTextPasteService? paste = null)
    {
        var hotkeys = new HotkeyService(new FakeHotkeyBackend(), NullLogger<HotkeyService>.Instance);
        return new ClipboardModule(hotkeys, backend, store, NullLogger<ClipboardModule>.Instance, paste);
    }

    private sealed class EmittingPasteBackend(FakeClipboardBackend clipboard) : IPlainTextClipboardBackend
    {
        public object? CaptureSnapshot() => "snapshot";

        public bool TryGetPlainText(out string? text)
        {
            text = "formatted";
            return true;
        }

        public void SetPlainText(string text) => clipboard.Emit(text, ClipboardPrivacyFormats.None);

        public void SendPasteShortcut()
        {
        }

        public void RestoreSnapshot(object? snapshot) => clipboard.Emit("restored", ClipboardPrivacyFormats.None);
    }

    private sealed class FakeClipboardBackend : IClipboardBackend
    {
        public event Action<ClipboardChangedEvent>? ClipboardChanged;
        public void StartListening() { }
        public void StopListening() { }
        public void PasteText(string text) { }
        public void Emit(string text, ClipboardPrivacyFormats privacy) => ClipboardChanged?.Invoke(new ClipboardChangedEvent(text, privacy));
        public void Dispose() { }
    }

    private sealed class FakeHotkeyBackend : IHotkeyBackend
    {
        public event Action<int>? HotkeyPressed
        {
            add { }
            remove { }
        }

        public bool Register(int id, HotkeyModifiers modifiers, int virtualKey) => true;
        public bool Unregister(int id) => true;
        public void Dispose() { }
    }
}
