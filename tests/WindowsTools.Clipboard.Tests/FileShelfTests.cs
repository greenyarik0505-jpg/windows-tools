using WindowsTools.Modules.Clipboard;
using Xunit;

namespace WindowsTools.Clipboard.Tests;

/// <summary>
/// Tests for FileShelf.
/// </summary>
public sealed class FileShelfTests
{
    /// <summary>
    /// Verifies: Add files deduplicates case insensitively and removes and clears.
    /// </summary>
    [Fact]
    public void AddFilesDeduplicatesCaseInsensitivelyAndRemovesAndClears()
    {
        var shelf = new FileShelfStore();

        var added = shelf.AddFiles([@"C:\temp\a.txt", @"c:\temp\A.txt", @"C:\temp\b.png"]);

        Assert.Equal(2, added);
        Assert.Equal(2, shelf.GetFiles().Count);

        Assert.True(shelf.RemoveFile(@"C:\temp\a.txt"));
        Assert.Single(shelf.GetFiles());

        shelf.Clear();
        Assert.Empty(shelf.GetFiles());
    }
}
