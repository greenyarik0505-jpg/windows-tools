using WindowsTools.Modules.Tools.RadialMenu;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class RadialMenuControllerTests
{
    [Fact]
    public void GetSectorIndex_RespectsDeadzoneAndAngles()
    {
        Assert.Equal(-1, RadialMenuController.GetSectorIndex(5, 5, 4, deadzoneRadius: 16));
        Assert.Equal(0, RadialMenuController.GetSectorIndex(10, -50, 4));  // Top-right -> sector 0
        Assert.Equal(1, RadialMenuController.GetSectorIndex(50, 10, 4));   // Bottom-right -> sector 1
        Assert.Equal(2, RadialMenuController.GetSectorIndex(-10, 50, 4));  // Bottom-left -> sector 2
        Assert.Equal(3, RadialMenuController.GetSectorIndex(-50, -10, 4)); // Top-left -> sector 3
    }

    [Fact]
    public void ExecuteAtOffset_InvokesSelectedAction()
    {
        var controller = new RadialMenuController();
        var invoked = string.Empty;
        controller.RegisterAction(new RadialAction("a", "First", () => invoked = "a"));
        controller.RegisterAction(new RadialAction("b", "Second", () => invoked = "b"));

        Assert.True(controller.ExecuteAtOffset(-40, 0));
        Assert.Equal("b", invoked);
    }
}
