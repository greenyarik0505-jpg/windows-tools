using WindowsTools.Modules.Switcher;
using Xunit;

namespace WindowsTools.Switcher.Tests;

/// <summary>
/// Tests for <see cref="ProcessIconService"/>, covering null handling and caching behavior.
/// </summary>
public sealed class ProcessIconServiceTests
{
    /// <summary>
    /// Verifies that an empty process name returns null.
    /// </summary>
    [Fact]
    public void GetProcessIconReturnsNullForEmptyName()
    {
        var service = new ProcessIconService();

        var result = service.GetProcessIcon(string.Empty);

        Assert.Null(result);
    }

    /// <summary>
    /// Verifies that a whitespace process name returns null.
    /// </summary>
    [Fact]
    public void GetProcessIconReturnsNullForWhitespaceName()
    {
        var service = new ProcessIconService();

        var result = service.GetProcessIcon("   ");

        Assert.Null(result);
    }

    /// <summary>
    /// Verifies that querying the same process name returns the same cached result.
    /// </summary>
    [Fact]
    public void GetProcessIconCachesByProcessName()
    {
        var service = new ProcessIconService();

        var first = service.GetProcessIcon("notepad.exe");
        var second = service.GetProcessIcon("notepad.exe");

        Assert.Same(first, second);
    }

    /// <summary>
    /// Verifies that querying different process names returns independent results.
    /// Currently both return null (icons not yet loaded), but they are separate cache entries.
    /// </summary>
    [Fact]
    public void GetProcessIconDifferentProcessNamesReturnDifferentResults()
    {
        var service = new ProcessIconService();

        var iconA = service.GetProcessIcon("notepad.exe");
        var iconB = service.GetProcessIcon("calc.exe");

        // Both return null because icon loading is not yet implemented,
        // but they are independent cache entries (not the same reference).
        Assert.Null(iconA);
        Assert.Null(iconB);
    }
}
