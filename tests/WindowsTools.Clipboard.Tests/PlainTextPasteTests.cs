using WindowsTools.Modules.Clipboard;
using Xunit;

namespace WindowsTools.Clipboard.Tests;

/// <summary>
/// Tests for PlainTextPaste.
/// </summary>
public sealed class PlainTextPasteTests
{
    /// <summary>
    /// Verifies: Paste as plain text restores original snapshot and suppresses history.
    /// </summary>
    [Fact]
    public async Task PasteAsPlainTextRestoresOriginalSnapshotAndSuppressesHistory()
    {
        var backend = new FakePlainTextBackend("hello");
        var service = new PlainTextPasteService(backend, delay: (_, _) => Task.CompletedTask);

        var ok = await service.PasteAsPlainTextAsync();

        Assert.True(ok);
        Assert.True(backend.WasPasteSent);
        Assert.True(backend.WasSnapshotRestored);
        Assert.False(service.IsSuppressingHistory);
        Assert.True(backend.SuppressedDuringSet);
    }

    /// <summary>
    /// Verifies: Restore waits until target app had time to paste.
    /// </summary>
    [Fact]
    public async Task RestoreWaitsUntilTargetAppHadTimeToPaste()
    {
        var backend = new FakePlainTextBackend("hello");
        var restoreDelay = new TaskCompletionSource();
        var waits = new List<TimeSpan>();
        var service = new PlainTextPasteService(
            backend,
            TimeSpan.FromMilliseconds(400),
            (duration, _) =>
            {
                waits.Add(duration);
                return waits.Count == 1 ? restoreDelay.Task : Task.CompletedTask;
            });

        var pasting = service.PasteAsPlainTextAsync();

        Assert.True(backend.WasPasteSent);
        Assert.False(backend.WasSnapshotRestored);
        Assert.True(service.IsSuppressingHistory);

        restoreDelay.SetResult();
        Assert.True(await pasting);

        Assert.True(backend.WasSnapshotRestored);
        Assert.False(service.IsSuppressingHistory);
        Assert.Equal(TimeSpan.FromMilliseconds(400), waits[0]);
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
