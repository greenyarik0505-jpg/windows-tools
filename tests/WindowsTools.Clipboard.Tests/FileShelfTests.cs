using WindowsTools.Modules.Clipboard;

namespace WindowsTools.Clipboard.Tests;

public sealed class FileShelfTests
{
    [Fact]
    public void AddFiles_DeduplicatesCaseInsensitively_AndRemovesAndClears()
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
