using WindowsTools.Modules.Tools.QuickPanel;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class QuickPanelControllerTests
{
    [Fact]
    public async Task ToggleAsyncFlipsStateAndReturnsFalseForUnknownId()
    {
        var controller = new QuickPanelController();
        var state = false;

        controller.RegisterToggle(new QuickToggleItem(
            "keep-awake",
            "Keep Awake",
            () => state,
            next =>
            {
                state = next;
                return Task.CompletedTask;
            }));

        Assert.True(await controller.ToggleAsync("keep-awake"));
        Assert.True(state);

        Assert.True(await controller.ToggleAsync("keep-awake"));
        Assert.False(state);

        Assert.False(await controller.ToggleAsync("missing"));
    }
}
