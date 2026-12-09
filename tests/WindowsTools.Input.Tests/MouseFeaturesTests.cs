using WindowsTools.Modules.Input;
using Xunit;

namespace WindowsTools.Input.Tests;

/// <summary>
/// Tests for MouseFeatures.
/// </summary>
public sealed class MouseFeaturesTests
{
    /// <summary>
    /// Verifies: Transform inverts vertical and maps shift to horizontal.
    /// </summary>
    [Fact]
    public void TransformInvertsVerticalAndMapsShiftToHorizontal()
    {
        var (v1, h1) = MouseScrollTransformer.Transform(120, isShiftHeld: false, invertVertical: true, horizontalWithShift: true);
        Assert.Equal(-120, v1);
        Assert.Equal(0, h1);

        var (v2, h2) = MouseScrollTransformer.Transform(120, isShiftHeld: true, invertVertical: false, horizontalWithShift: true);
        Assert.Equal(0, v2);
        Assert.Equal(120, h2);
    }

    /// <summary>
    /// Verifies: Invert vertical does not invert shift horizontal scrolling.
    /// </summary>
    [Fact]
    public void InvertVerticalDoesNotInvertShiftHorizontalScrolling()
    {
        var (vertical, horizontal) = MouseScrollTransformer.Transform(120, isShiftHeld: true, invertVertical: true, horizontalWithShift: true);

        Assert.Equal(0, vertical);
        Assert.Equal(120, horizontal);
    }

    /// <summary>
    /// Verifies: Smooth scroll interpolator preserves exact total delta.
    /// </summary>
    [Fact]
    public void SmoothScrollInterpolatorPreservesExactTotalDelta()
    {
        var interpolator = new SmoothScrollInterpolator(steps: 5);
        var parts = interpolator.SplitDelta(120);

        Assert.Equal(5, parts.Count);
        Assert.Equal(120, parts.Sum());
    }

    /// <summary>
    /// Verifies: Mouse button mapper defaults and custom bindings work.
    /// </summary>
    [Fact]
    public void MouseButtonMapperDefaultsAndCustomBindingsWork()
    {
        var mapper = new MouseButtonMapper();
        Assert.Equal("BrowserBack", mapper.ResolveAction(1));

        mapper.SetBinding(1, "SwitchDesktopLeft");
        Assert.Equal("SwitchDesktopLeft", mapper.ResolveAction(1));
    }
}
