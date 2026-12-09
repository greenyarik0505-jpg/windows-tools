using System.Globalization;
using System.Text;
using WindowsTools.Modules.Agents.ClaudeCode;
using WindowsTools.Modules.Agents.Pricing;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for the API cost estimate. Expected values are worked out by hand from the dated price table.
/// </summary>
public sealed class PricingTests
{
    /// <summary>Every counter has its own price; cache reads are far cheaper than input.</summary>
    [Fact]
    public void EstimatePricesEachCounterSeparately()
    {
        // claude-opus-5-5: input 4, output 20, cache read 0.20, 5m write 5 ($/MTok).
        var cost = ModelPrices.Estimate("claude-opus-5-5", new TokenUsage(Input: 1_000_000, Output: 100_000, CacheCreation: 200_000, CacheRead: 2_000_000));

        Assert.Equal(4m + 2m + 1m + 0.4m, cost);
    }

    /// <summary>OpenAI and OpenCode ids carry a provider prefix; cloud ids and dated snapshots name the same model.</summary>
    [Theory]
    [InlineData("gpt-6.1-terra")]
    [InlineData("openai/gpt-6.1-terra")]
    [InlineData("GPT-6.1-TERRA")]
    public void FindNormalizesOpenAiIds(string model) =>
        Assert.Equal(1m, ModelPrices.Find(model)?.Input);

    /// <summary>Claude ids from OpenCode, dated snapshots and cloud platforms all resolve to one price.</summary>
    [Theory]
    [InlineData("anthropic/claude-haiku-4-5")]
    [InlineData("claude-haiku-4-5-20251001")]
    [InlineData("global.anthropic.claude-haiku-4-5-20251001-v1:0")]
    public void FindNormalizesClaudeIds(string model) =>
        Assert.Equal(1m, ModelPrices.Find(model)?.Input);

    /// <summary>An unknown model gets no price at all, never a guess from a similar name and never zero.</summary>
    [Theory]
    [InlineData("gpt-5.5-codex")]
    [InlineData("claude-opus")]
    [InlineData("some-local-model")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownModelHasNoCost(string? model) =>
        Assert.Null(ModelPrices.Estimate(model, new TokenUsage(1000, 1000, 0, 0)));

    /// <summary>One-hour cache writes cost more than five-minute ones.</summary>
    [Fact]
    public void RequestEstimateSplitsCacheWrites()
    {
        // claude-sonnet-5-5: 5m write 2.50, 1h write 4.
        var cost = ModelPrices.Estimate("claude-sonnet-5-5", new RequestUsage(0, 0, 0, CacheWrite5m: 1_000_000, CacheWrite1h: 1_000_000));

        Assert.Equal(6.5m, cost);
    }

    /// <summary>Claude Haiku 5.5 switches to the higher tier when the whole prompt, cache included, is above 100K.</summary>
    [Fact]
    public void RequestEstimateUsesLongPromptTier()
    {
        var shortPrompt = ModelPrices.Estimate("claude-haiku-5-5", new RequestUsage(Input: 50_000, Output: 0, CacheRead: 50_000, 0, 0));
        var longPrompt = ModelPrices.Estimate("claude-haiku-5-5", new RequestUsage(Input: 50_000, Output: 0, CacheRead: 50_001, 0, 0));

        Assert.Equal(((50_000 * 0.10m) + (50_000 * 0.01m)) / 1_000_000m, shortPrompt);
        Assert.Equal(((50_000 * 0.50m) + (50_001 * 0.05m)) / 1_000_000m, longPrompt);
    }

    /// <summary>Fast mode doubles the price where it is listed and is unknown elsewhere; US-only inference adds 10 %.</summary>
    [Fact]
    public void RequestEstimateAppliesSpeedAndRegion()
    {
        var usage = new RequestUsage(Input: 1_000_000, Output: 0, 0, 0, 0);

        Assert.Equal(8m, ModelPrices.Estimate("claude-opus-5-5", usage with { Fast = true }));
        Assert.Equal(4.4m, ModelPrices.Estimate("claude-opus-5-5", usage with { UsOnly = true }));
        Assert.Null(ModelPrices.Estimate("claude-sonnet-5-5", usage with { Fast = true }));
    }

    /// <summary>The transcript reader prices each response with its own model and cache split, and counts it once.</summary>
    [Fact]
    public void TranscriptReaderSumsPerResponseCost()
    {
        var reader = new ClaudeTranscriptReader("unused");

        // Two lines of the same response (one per content block) must be priced once.
        Process(reader, Assistant("m1", "r1", "claude-opus-5-5", input: 1_000_000, write1h: 1_000_000));
        Process(reader, Assistant("m1", "r1", "claude-opus-5-5", input: 1_000_000, write1h: 1_000_000));
        Process(reader, Assistant("m2", "r2", "claude-haiku-4-5", input: 1_000_000, write1h: 0));

        // Opus: 4 + 8 (1h write); Haiku 4.5: 1.
        Assert.Equal(13m, reader.EstimatedCostUsd);

        Process(reader, Assistant("m3", "r3", "claude-unknown-9", input: 10, write1h: 0));
        Assert.Null(reader.EstimatedCostUsd);
    }

    /// <summary>Cost is shown as an estimate in the user's number format, and an unknown price is said out loud.</summary>
    [Fact]
    public void ActivityShowsCostOrUnknownPrice()
    {
        var session = new AgentSession(
            AgentKind.Codex, "t", "demo", @"C:\demo", AgentSessionState.Idle, null, "gpt-x", new TokenUsage(10, 10, 0, 0), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Contains("price unknown", AgentHub.ToActivity(session).Subtitle, StringComparison.Ordinal);
            Assert.Contains("API prices", AgentHub.ToActivity(session with { EstimatedCostUsd = 1.5m }).Subtitle, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    /// <summary>Numbers follow the user's culture; tiny amounts do not round to a misleading zero.</summary>
    [Theory]
    [InlineData(0, "en-US", "0.00")]
    [InlineData(0.004, "en-US", "<0.01")]
    [InlineData(1.234, "en-US", "1.23")]
    [InlineData(1.234, "uk-UA", "1,23")]
    [InlineData(1234.5, "en-US", "1,235")]
    public void FormatUsdFollowsCulture(double value, string culture, string expected) =>
        Assert.Equal(expected, AgentHub.FormatUsd((decimal)value, CultureInfo.GetCultureInfo(culture)));

    private static void Process(ClaudeTranscriptReader reader, string line) => reader.ProcessLine(Encoding.UTF8.GetBytes(line));

    private static string Assistant(string id, string requestId, string model, long input, long write1h) =>
        $$$"""{"type":"assistant","requestId":"{{{requestId}}}","message":{"id":"{{{id}}}","model":"{{{model}}}","usage":{"input_tokens":{{{input}}},"output_tokens":0,"cache_read_input_tokens":0,"cache_creation_input_tokens":{{{write1h}}},"cache_creation":{"ephemeral_5m_input_tokens":0,"ephemeral_1h_input_tokens":{{{write1h}}}},"speed":"standard","inference_geo":"global"},"content":[]}}""";
}
