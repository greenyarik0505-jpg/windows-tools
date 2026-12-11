using WindowsTools.Modules.Island.Watch;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests Watch frame change detection, settled quiet condition, and text-appears matching.</summary>
public sealed class IslandWatchTests
{
    /// <summary>Verifies AnyChange, Settled delay, and TextAppears trigger modes accurately.</summary>
    [Fact]
    public void EvaluatesAnyChangeSettledAndTextTriggers()
    {
        var eval = new WatchEvaluator();
        var frameA = new byte[64 * 64 * 4];
        var frameB = new byte[64 * 64 * 4];
        Array.Fill(frameB, (byte)200);
        var start = DateTimeOffset.UtcNow;

        var anyCfg = new WatchConfig(1, "Build", WatchTriggerMode.AnyChange, string.Empty, WatchRegion.Full, TimeSpan.FromSeconds(3));
        Assert.False(eval.Evaluate(frameA, 64, 64, anyCfg, null, start).Triggered);
        Assert.True(eval.Evaluate(frameB, 64, 64, anyCfg, null, start.AddSeconds(1)).Triggered);

        eval.Reset();
        var settledCfg = anyCfg with { Mode = WatchTriggerMode.Settled };
        Assert.False(eval.Evaluate(frameA, 64, 64, settledCfg, null, start).Triggered);
        Assert.False(eval.Evaluate(frameB, 64, 64, settledCfg, null, start.AddSeconds(1)).Triggered);
        Assert.False(eval.Evaluate(frameB, 64, 64, settledCfg, null, start.AddSeconds(2)).Triggered);
        Assert.True(eval.Evaluate(frameB, 64, 64, settledCfg, null, start.AddSeconds(5)).Triggered);

        eval.Reset();
        var ocrCfg = anyCfg with { Mode = WatchTriggerMode.TextAppears, TargetText = "Build succeeded" };
        Assert.False(eval.Evaluate(frameA, 64, 64, ocrCfg, "Compiling...", start).Triggered);
        Assert.True(eval.Evaluate(frameA, 64, 64, ocrCfg, "Done: Build Succeeded!", start.AddSeconds(1)).Triggered);
    }
}
