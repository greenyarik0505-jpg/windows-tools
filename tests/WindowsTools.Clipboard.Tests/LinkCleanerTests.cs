using WindowsTools.Modules.Clipboard;
using Xunit;

namespace WindowsTools.Clipboard.Tests;

/// <summary>
/// Tests for LinkCleaner.
/// </summary>
public sealed class LinkCleanerTests
{
    /// <summary>
    /// Verifies: Clean url removes tracking params and preserves functional params.
    /// </summary>
    [Fact]
    public void CleanUrlRemovesTrackingParamsAndPreservesFunctionalParams()
    {
        const string dirty = "https://example.com/watch?v=12345&utm_source=x&fbclid=abc&t=30s";
        var cleaned = LinkCleaner.CleanUrl(dirty);

        Assert.Equal("https://example.com/watch?v=12345&t=30s", cleaned);
    }

    /// <summary>
    /// Verifies: Clean url returns original for non url text.
    /// </summary>
    [Fact]
    public void CleanUrlReturnsOriginalForNonUrlText()
    {
        const string text = "not a url";
        Assert.Equal(text, LinkCleaner.CleanUrl(text));
    }

    /// <summary>
    /// Verifies: Clean url keeps cyrillic path and fragment unchanged.
    /// </summary>
    [Fact]
    public void CleanUrlKeepsCyrillicPathAndFragmentUnchanged()
    {
        const string dirty = "https://example.com/шлях/сторінка?utm_source=x&id=5#розділ";

        Assert.Equal("https://example.com/шлях/сторінка?id=5#розділ", LinkCleaner.CleanUrl(dirty));
    }

    /// <summary>
    /// Verifies: Clean url drops question mark when only tracking params were there.
    /// </summary>
    [Fact]
    public void CleanUrlDropsQuestionMarkWhenOnlyTrackingParamsWereThere()
    {
        Assert.Equal("https://example.com/a", LinkCleaner.CleanUrl("https://example.com/a?utm_source=x&gclid=y"));
    }
}
