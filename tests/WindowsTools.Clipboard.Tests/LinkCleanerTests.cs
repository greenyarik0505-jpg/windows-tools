using WindowsTools.Modules.Clipboard;

namespace WindowsTools.Clipboard.Tests;

public sealed class LinkCleanerTests
{
    [Fact]
    public void CleanUrl_RemovesTrackingParams_AndPreservesFunctionalParams()
    {
        const string dirty = "https://example.com/watch?v=12345&utm_source=x&fbclid=abc&t=30s";
        var cleaned = LinkCleaner.CleanUrl(dirty);

        Assert.Equal("https://example.com/watch?v=12345&t=30s", cleaned);
    }

    [Fact]
    public void CleanUrl_ReturnsOriginal_ForNonUrlText()
    {
        const string text = "not a url";
        Assert.Equal(text, LinkCleaner.CleanUrl(text));
    }
}
