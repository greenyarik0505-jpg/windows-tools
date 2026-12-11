using WindowsTools.Modules.Clipboard;
using Xunit;

namespace WindowsTools.Clipboard.Tests;

/// <summary>
/// Tests for RichClipboardStore.
/// </summary>
public sealed class RichClipboardStoreTests
{
    /// <summary>
    /// Verifies: Pinned items are never evicted by max items limit.
    /// </summary>
    [Fact]
    public void PinnedItemsAreNeverEvictedByMaxItemsLimit()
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

    /// <summary>
    /// Verifies: Image size limit evicts oldest unpinned image.
    /// </summary>
    [Fact]
    public void ImageSizeLimitEvictsOldestUnpinnedImage()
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

    /// <summary>
    /// Verifies: Evicted and removed images have their files deleted.
    /// </summary>
    [Fact]
    public void EvictedAndRemovedImagesHaveTheirFilesDeleted()
    {
        var deleted = new List<string>();
        var store = new RichClipboardStore(maxItems: 10, maxTotalImageBytes: 1000, deleteFile: deleted.Add);
        var img1 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Image, null, null, "1.png", 600, [], DateTimeOffset.UtcNow);
        var img2 = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Image, null, null, "2.png", 600, [], DateTimeOffset.UtcNow);

        store.Add(img1);
        store.Add(img2);
        Assert.Equal(["1.png"], deleted);

        Assert.True(store.Remove(img2.Id));
        Assert.Equal(["1.png", "2.png"], deleted);
        Assert.Empty(store.GetAll());
    }

    /// <summary>
    /// Verifies: Image above single image limit is rejected and its file deleted.
    /// </summary>
    [Fact]
    public void ImageAboveSingleImageLimitIsRejectedAndItsFileDeleted()
    {
        var deleted = new List<string>();
        var store = new RichClipboardStore(maxSingleImageBytes: 500, deleteFile: deleted.Add);
        var huge = new RichClipboardEntry(Guid.NewGuid(), ClipboardItemKind.Image, null, null, "huge.png", 501, [], DateTimeOffset.UtcNow);

        Assert.False(store.Add(huge));
        Assert.Empty(store.GetAll());
        Assert.Equal(["huge.png"], deleted);
    }
}
