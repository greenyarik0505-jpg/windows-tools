using WindowsTools.Modules.Input;

namespace WindowsTools.Input.Tests;

public sealed class MouseFeaturesTests
{
    [Fact]
    public void Transform_InvertsVerticalAndMapsShiftToHorizontal()
    {
        var (v1, h1) = MouseScrollTransformer.Transform(120, isShiftHeld: false, invertVertical: true, horizontalWithShift: true);
        Assert.Equal(-120, v1);
        Assert.Equal(0, h1);

        var (v2, h2) = MouseScrollTransformer.Transform(120, isShiftHeld: true, invertVertical: false, horizontalWithShift: true);
        Assert.Equal(0, v2);
        Assert.Equal(120, h2);
    }

    [Fact]
    public void SmoothScrollInterpolator_PreservesExactTotalDelta()
    {
        var interpolator = new SmoothScrollInterpolator(steps: 5);
        var parts = interpolator.SplitDelta(120);

        Assert.Equal(5, parts.Count);
        Assert.Equal(120, parts.Sum());
    }

    [Fact]
    public void MouseButtonMapper_DefaultsAndCustomBindingsWork()
    {
        var mapper = new MouseButtonMapper();
        Assert.Equal("BrowserBack", mapper.ResolveAction(1));

        mapper.SetBinding(1, "SwitchDesktopLeft");
        Assert.Equal("SwitchDesktopLeft", mapper.ResolveAction(1));
    }
}
