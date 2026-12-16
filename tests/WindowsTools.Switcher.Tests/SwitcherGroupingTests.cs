using WindowsTools.Modules.Switcher;
using Xunit;

namespace WindowsTools.Switcher.Tests;

/// <summary>
/// Tests for SwitcherGrouping.
/// </summary>
public sealed class SwitcherGroupingTests
{
    /// <summary>
    /// Verifies: Filter by process returns only windows of same app.
    /// </summary>
    [Fact]
    public void FilterByProcessReturnsOnlyWindowsOfSameApp()
    {
        var items = new[]
        {
            new SwitcherWindowItem(1, "Doc1 - Code", "Code", true, false, false, false),
            new SwitcherWindowItem(2, "Terminal", "WindowsTerminal", true, false, false, false),
            new SwitcherWindowItem(3, "Doc2 - Code", "code", true, false, false, false),
        };

        var result = SwitcherGrouping.FilterByProcess(items, "Code");

        Assert.Equal(2, result.Count);
        Assert.Contains(result, w => w.Hwnd == (nint)1);
        Assert.Contains(result, w => w.Hwnd == (nint)3);
    }

    /// <summary>
    /// Verifies: Group by app groups windows by process case insensitively.
    /// </summary>
    [Fact]
    public void GroupByAppGroupsWindowsByProcessCaseInsensitively()
    {
        var items = new[]
        {
            new SwitcherWindowItem(1, "Doc1 - Code", "Code", true, false, false, false),
            new SwitcherWindowItem(2, "Terminal", "WindowsTerminal", true, false, false, false),
            new SwitcherWindowItem(3, "Doc2 - Code", "code", true, false, false, false),
        };

        var groups = SwitcherGrouping.GroupByApp(items);

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Windows.Count);
        Assert.Single(groups[1].Windows);
    }
}
