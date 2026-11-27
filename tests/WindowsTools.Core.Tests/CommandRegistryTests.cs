using WindowsTools.Core.Commands;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Unit tests for <see cref="CommandRegistry"/> and <see cref="QuickToggleRegistry"/>.
/// </summary>
public sealed class CommandRegistryTests
{
    /// <summary>
    /// Verifies fuzzy matching, recent command prioritization, and unregistration.
    /// </summary>
    [Fact]
    public async Task SearchPrioritizesRecentCommandsAndRemovesDisposedCommands()
    {
        var registry = new CommandRegistry();
        var executed = 0;

        using var reg1 = registry.RegisterCommand(new AppCommandDescriptor(
            "tools.keep-awake",
            "tools",
            "Keep Awake",
            "Prevent sleep",
            ["caffeine"],
            _ =>
            {
                executed++;
                return Task.CompletedTask;
            }));

        var reg2 = registry.RegisterCommand(new AppCommandDescriptor(
            "tools.color-picker",
            "tools",
            "Color Picker",
            "Pick screen color",
            ["eyedropper"],
            _ => Task.CompletedTask));

        var fuzzy = registry.Search("ka");
        Assert.Single(fuzzy);
        Assert.Equal("tools.keep-awake", fuzzy[0].Id);

        Assert.True(await registry.ExecuteAsync("tools.keep-awake"));
        Assert.Equal(1, executed);

        var all = registry.Search(string.Empty);
        Assert.Equal("tools.keep-awake", all[0].Id);

        reg2.Dispose();
        Assert.Single(registry.Commands);
    }
}
