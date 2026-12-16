using WindowsTools.Interop;
using WindowsTools.Modules.Tools.ColorPicker;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ColorPickerControllerTests
{
    private sealed class FakeSampler : IScreenColorSamplerInterop
    {
        public bool TryGetRgbAt(int x, int y, out byte r, out byte g, out byte b)
        {
            r = 12;
            g = 34;
            b = 56;
            return x == 10 && y == 20;
        }
    }

    [Fact]
    public void ColorSample_FormatsHexRgbAndHsl()
    {
        var red = new ColorSample(255, 0, 0);
        Assert.Equal("#FF0000", red.ToHex());
        Assert.Equal("rgb(255, 0, 0)", red.ToRgb());
        Assert.Equal("hsl(0, 100%, 50%)", red.ToHsl());
    }

    [Fact]
    public void RecordPick_DeduplicatesAndCapsHistory()
    {
        var controller = new ColorPickerController(new FakeSampler());
        for (byte i = 0; i < 15; i++)
        {
            controller.RecordPick(new ColorSample(i, 0, 0));
        }

        Assert.Equal(12, controller.History.Count);
        Assert.Equal(new ColorSample(14, 0, 0), controller.History[0]);

        controller.RecordPick(new ColorSample(10, 0, 0));
        Assert.Equal(12, controller.History.Count);
        Assert.Equal(new ColorSample(10, 0, 0), controller.History[0]);
    }

    [Fact]
    public void TrySampleUnderCursor_UsesInteropSampler()
    {
        var controller = new ColorPickerController(new FakeSampler());
        Assert.False(controller.TrySampleUnderCursor(out _));
    }
}
