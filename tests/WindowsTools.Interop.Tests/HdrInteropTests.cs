using Xunit;
using Xunit.Abstractions;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Verifies the HDR state reader and the screen colour gain helpers.
/// </summary>
public sealed class HdrInteropTests(ITestOutputHelper output)
{
    /// <summary>The raw SDR white level is a multiplier of 80 nits, times 1000, as Microsoft documents.</summary>
    [Theory]
    [InlineData(1000u, 80d)]
    [InlineData(2000u, 160d)]
    [InlineData(3000u, 240d)]
    public void SdrWhiteLevelConvertsToNits(uint raw, double expectedNits)
    {
        Assert.Equal(expectedNits, HdrDisplayInterop.SdrWhiteLevelToNits(raw), precision: 6);
    }

    /// <summary>Reading HDR state works on any machine, including CI without a display, and never throws.</summary>
    [Fact]
    public void GetDisplaysReturnsWellFormedEntries()
    {
        var displays = new HdrDisplayInterop().GetDisplays();

        foreach (var display in displays)
        {
            output.WriteLine($"'{display.FriendlyName}' hdrSupported={display.IsHdrSupported} hdrActive={display.IsHdrActive} sdrWhite={display.SdrWhiteLevelNits}");
            Assert.False(string.IsNullOrEmpty(display.Id));
            Assert.True(!display.IsHdrActive || display.IsHdrSupported);
            Assert.True(display.SdrWhiteLevelNits is null or > 0);
        }
    }

    /// <summary>The gain matrix scales only the colour channels; gain 1 is the identity.</summary>
    [Fact]
    public void GainEffectScalesColourChannelsOnly()
    {
        Assert.True(ScreenColorGainInterop.IsIdentity(ScreenColorGainInterop.CreateGainEffect(1f)));

        var boosted = ScreenColorGainInterop.CreateGainEffect(1.5f);
        Assert.False(ScreenColorGainInterop.IsIdentity(boosted));
        var matrix = boosted.transform.AsSpan();
        Assert.Equal(1.5f, matrix[0]);
        Assert.Equal(1.5f, matrix[6]);
        Assert.Equal(1.5f, matrix[12]);
        Assert.Equal(1f, matrix[18]);
        Assert.Equal(1f, matrix[24]);
        Assert.Equal(5, matrix.ToArray().Count(v => v != 0));
    }

    /// <summary>Gains outside the supported range are rejected before anything touches the screen.</summary>
    [Theory]
    [InlineData(0.5f)]
    [InlineData(4.5f)]
    [InlineData(float.NaN)]
    public void OutOfRangeGainThrows(float gain)
    {
        using var interop = new ScreenColorGainInterop();

        Assert.Throws<ArgumentOutOfRangeException>(() => interop.TryApplyGain(gain));
    }

    /// <summary>Reset without a prior boost is a no-op and can be repeated.</summary>
    [Fact]
    public void ResetWithoutBoostIsSafe()
    {
        using var interop = new ScreenColorGainInterop();

        interop.Reset();
        interop.Reset();
    }
}
