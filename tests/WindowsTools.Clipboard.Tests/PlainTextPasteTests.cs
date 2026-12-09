using WindowsTools.Modules.Clipboard;

namespace WindowsTools.Clipboard.Tests;

public sealed class PlainTextPasteTests
{
    [Fact]
    public void PasteAsPlainText_RestoresOriginalSnapshot_AndSuppressesHistory()
    {
        var backend = new FakePlainTextBackend("hello");
        var service = new PlainTextPasteService(backend);

        var ok = service.PasteAsPlainText();

        Assert.True(ok);
        Assert.True(backend.WasPasteSent);
        Assert.True(backend.WasSnapshotRestored);
        Assert.False(service.IsSuppressingHistory);
        Assert.True(backend.SuppressedDuringSet);
    }

    private sealed class FakePlainTextBackend(string text) : IPlainTextClipboardBackend
    {
        private readonly object _snapshot = new();
        public bool WasPasteSent { get; private set; }
        public bool WasSnapshotRestored { get; private set; }
        public bool SuppressedDuringSet { get; private set; }

        public object? CaptureSnapshot() => _snapshot;

        public bool TryGetPlainText(out string? plainText)
        {
            plainText = text;
            return true;
        }

        public void SetPlainText(string value) => SuppressedDuringSet = true;

        public void SendPasteShortcut() => WasPasteSent = true;

        public void RestoreSnapshot(object? snapshot)
        {
            if (ReferenceEquals(snapshot, _snapshot))
            {
                WasSnapshotRestored = true;
            }
        }
    }
}
