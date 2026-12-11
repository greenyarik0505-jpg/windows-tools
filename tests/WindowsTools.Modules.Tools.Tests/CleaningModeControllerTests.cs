using WindowsTools.Modules.Tools.CleaningMode;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class CleaningModeControllerTests
{
    [Fact]
    public void EnableAndDisable_TogglesStateAndRejectsNonPositiveDuration()
    {
        using var controller = new CleaningModeController();
        Assert.False(controller.IsActive);

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.Enable(TimeSpan.Zero));

        controller.Enable(TimeSpan.FromSeconds(30));
        Assert.True(controller.IsActive);

        controller.Disable();
        Assert.False(controller.IsActive);
    }
}
