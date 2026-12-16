using WindowsTools.Modules.Tools.CommandBar;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class CommandBarControllerTests
{
    [Fact]
    public async Task SearchAndExecuteAsyncFindsAndRunsCommands()
    {
        var controller = new CommandBarController();
        var ran = false;

        controller.RegisterCommand(new CommandEntry(
            "keep-awake",
            "Toggle Keep Awake",
            "Tools",
            () =>
            {
                ran = true;
                return Task.CompletedTask;
            }));
        controller.RegisterCommand(new CommandEntry(
            "kill-process",
            "Kill Process",
            "System",
            () => Task.CompletedTask));

        var matches = controller.Search("awake");
        Assert.Single(matches);
        Assert.Equal("keep-awake", matches[0].Id);

        Assert.True(await controller.ExecuteAsync("keep-awake"));
        Assert.True(ran);
        Assert.False(await controller.ExecuteAsync("unknown"));
    }
}
