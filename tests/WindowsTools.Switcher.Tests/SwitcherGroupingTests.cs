using WindowsTools.Modules.Switcher;

namespace WindowsTools.Switcher.Tests;

public sealed class SwitcherGroupingTests
{
    [Fact]
    public void FilterByProcess_ReturnsOnlyWindowsOfSameApp()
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

    [Fact]
    public void GroupByApp_GroupsWindowsByProcessCaseInsensitively()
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
