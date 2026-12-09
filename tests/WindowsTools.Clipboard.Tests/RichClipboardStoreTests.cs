using WindowsTools.Modules.Clipboard;

namespace WindowsTools.Clipboard.Tests;

public sealed class RichClipboardStoreTests
{
    [Fact]
    public void PinnedItems_AreNeverEvictedByMaxItemsLimit()
    {
        var store = new RichClipboardStore(maxItems: 2);
        var pinned = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Text, "pinned", null, null, 0, [], DateTimeOffset.UtcNow, IsPinned: true);
        var normal1 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Text, "normal1", null, null, 0, [], DateTimeOffset.UtcNow);
        var normal2 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Text, "normal2", null, null, 0, [], DateTimeOffset.UtcNow);

        store.Add(pinned);
        store.Add(normal1);
        store.Add(normal2);

        var all = store.GetAll();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, e => e.Id == pinned.Id);
        Assert.Contains(all, e => e.Id == normal2.Id);
    }

    [Fact]
    public void ImageSizeLimit_EvictsOldestUnpinnedImage()
    {
        var store = new RichClipboardStore(maxItems: 10, maxTotalImageBytes: 1000);
        var img1 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Image, null, null, "1.png", 600, [], DateTimeOffset.UtcNow);
        var img2 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Image, null, null, "2.png", 600, [], DateTimeOffset.UtcNow);

        store.Add(img1);
        store.Add(img2);

        var all = store.GetAll();
        var single = Assert.Single(all);
        Assert.Equal(img2.Id, single.Id);
    }
}
