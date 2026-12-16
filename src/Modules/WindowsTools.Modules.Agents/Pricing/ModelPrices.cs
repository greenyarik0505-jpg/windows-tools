using System.Text.RegularExpressions;

namespace WindowsTools.Modules.Agents.Pricing;

/// <summary>
/// API list prices of one model in US dollars per million tokens.
/// </summary>
/// <param name="Input">Uncached input.</param>
/// <param name="Output">Output, including reasoning tokens.</param>
/// <param name="CacheRead">Cache hits.</param>
/// <param name="CacheWrite5m">Writes to the 5-minute cache; for OpenAI models the same as <paramref name="Input"/>.</param>
/// <param name="CacheWrite1h">Writes to the 1-hour cache.</param>
/// <param name="LongPrompt">Prices for a request whose prompt is above <paramref name="LongPromptThreshold"/>, if the model has such a tier.</param>
/// <param name="LongPromptThreshold">Prompt size (input + cache read + cache write) above which <paramref name="LongPrompt"/> applies.</param>
/// <param name="FastMultiplier">Price multiplier of fast mode, or <c>null</c> when the model has no fast mode price.</param>
internal sealed record ModelPrice(
    decimal Input,
    decimal Output,
    decimal CacheRead,
    decimal CacheWrite5m,
    decimal CacheWrite1h,
    ModelPrice? LongPrompt = null,
    long LongPromptThreshold = 0,
    decimal? FastMultiplier = null);

/// <summary>
/// Token counts of one API request, as Claude Code writes them, used to price a request on its own.
/// </summary>
internal readonly record struct RequestUsage(long Input, long Output, long CacheRead, long CacheWrite5m, long CacheWrite1h, bool Fast = false, bool UsOnly = false);

/// <summary>
/// The API price table and the cost estimate built on it. The result is what the tokens would cost on the
/// pay-as-you-go API, not what a subscription costs, so the UI always labels it as an estimate.
/// A model that is not in the table has no price: callers show "price unknown" instead of a guess.
/// </summary>
internal static partial class ModelPrices
{
    private const decimal _perMillion = 1_000_000m;

    // To update: copy the numbers from the pages below and change the date. Keep exact model ids only;
    // a model that is missing simply shows "price unknown".
    //
    // Anthropic, checked 2026-12-09: https://platform.claude.com/docs/en/about-claude/pricing
    //   Fast mode (Opus 5.5, Opus 5, Fable 5.2) is 2x input and output; inference_geo "us" is 1.1x.
    // OpenAI, checked 2026-12-09: https://developers.openai.com/api/docs/pricing (Standard tier).
    //   Prices up to 272K input tokens. Codex and OpenCode report only session totals, so the
    //   long-context tier and OpenAI cache writes cannot be applied and the estimate can be low.
    private static readonly Dictionary<string, ModelPrice> _prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-fable-5-2"] = new(8m, 40m, 0.20m, 10m, 16m, FastMultiplier: 2m),
        ["claude-fable-5-1"] = new(10m, 50m, 0.25m, 12.50m, 20m),
        ["claude-fable-5"] = new(10m, 50m, 1m, 12.50m, 20m),
        ["claude-opus-5-5"] = new(4m, 20m, 0.20m, 5m, 8m, FastMultiplier: 2m),
        ["claude-opus-5"] = new(5m, 25m, 0.50m, 6.25m, 10m, FastMultiplier: 2m),
        ["claude-opus-4-8"] = new(5m, 25m, 0.50m, 6.25m, 10m),
        ["claude-opus-4-7"] = new(5m, 25m, 0.50m, 6.25m, 10m),
        ["claude-opus-4-6"] = new(5m, 25m, 0.50m, 6.25m, 10m),
        ["claude-opus-4-5"] = new(5m, 25m, 0.50m, 6.25m, 10m),
        ["claude-sonnet-5-5"] = new(2m, 10m, 0.10m, 2.50m, 4m),
        ["claude-sonnet-5"] = new(2m, 10m, 0.20m, 2.50m, 4m),
        ["claude-sonnet-4-6"] = new(3m, 15m, 0.30m, 3.75m, 6m),
        ["claude-sonnet-4-5"] = new(3m, 15m, 0.30m, 3.75m, 6m),
        ["claude-haiku-5-5"] = new(
            0.10m, 0.50m, 0.01m, 0.125m, 0.20m, LongPrompt: new(0.50m, 2.50m, 0.05m, 0.625m, 1m), LongPromptThreshold: 100_000),
        ["claude-haiku-4-5"] = new(1m, 5m, 0.10m, 1.25m, 2m),

        ["gpt-6.2-astra"] = OpenAi(8m, 0.40m, 40m),
        ["gpt-6.2-sol"] = OpenAi(2m, 0.10m, 10m),
        ["gpt-6.1-sol"] = OpenAi(2m, 0.10m, 10m),
        ["gpt-6.1-terra"] = OpenAi(1m, 0.05m, 5m),
        ["gpt-6-astra"] = OpenAi(10m, 1m, 50m),
        ["gpt-6-sol"] = OpenAi(2m, 0.20m, 10m),
        ["gpt-6-luna"] = OpenAi(0.10m, 0.01m, 0.50m),
        ["gpt-5.6-sol"] = OpenAi(5m, 0.50m, 30m),
        ["gpt-5.6-terra"] = OpenAi(2m, 0.20m, 12m),
        ["gpt-5.6-luna"] = OpenAi(0.20m, 0.02m, 1.20m),
        ["gpt-5.5"] = OpenAi(5m, 0.50m, 30m),
        ["gpt-5.4"] = OpenAi(2.50m, 0.25m, 15m),
        ["gpt-5.4-mini"] = OpenAi(0.75m, 0.075m, 4.50m),
        ["gpt-5.3-codex"] = OpenAi(1.75m, 0.175m, 14m),
        ["gpt-5.2"] = OpenAi(1.75m, 0.175m, 14m),
        ["gpt-5.1"] = OpenAi(1.25m, 0.125m, 10m),
        ["gpt-5"] = OpenAi(1.25m, 0.125m, 10m),
        ["gpt-5-mini"] = OpenAi(0.25m, 0.025m, 2m),
    };

    /// <summary>Finds the price of a model id as agents write it (<c>claude-opus-5-5</c>, <c>openai/gpt-6-sol</c>, …).</summary>
    public static ModelPrice? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var id = model.Trim();
        id = id[(id.LastIndexOf('/') + 1)..];

        // Cloud ids such as "global.anthropic.claude-opus-5-5" or "…-v1:0" and dated snapshots name the same model.
        var cloud = id.IndexOf("anthropic.", StringComparison.OrdinalIgnoreCase);
        if (cloud >= 0)
        {
            id = id[(cloud + "anthropic.".Length)..];
        }

        id = Suffix().Replace(id, string.Empty);
        return _prices.GetValueOrDefault(id);
    }

    /// <summary>Estimates a session from its token totals. Returns <c>null</c> when the model is unknown.</summary>
    public static decimal? Estimate(string? model, TokenUsage tokens)
    {
        if (Find(model) is not { } price)
        {
            return null;
        }

        return ((tokens.Input * price.Input)
            + (tokens.Output * price.Output)
            + (tokens.CacheRead * price.CacheRead)
            + (tokens.CacheCreation * price.CacheWrite5m)) / _perMillion;
    }

    /// <summary>
    /// Prices one request with its own prompt-size tier, speed and region. Returns <c>null</c> when the model or
    /// its fast mode price is unknown.
    /// </summary>
    public static decimal? Estimate(string? model, RequestUsage usage)
    {
        if (Find(model) is not { } price)
        {
            return null;
        }

        var prompt = usage.Input + usage.CacheRead + usage.CacheWrite5m + usage.CacheWrite1h;
        if (price.LongPrompt is { } longPrompt && prompt > price.LongPromptThreshold)
        {
            price = longPrompt;
        }

        var multiplier = 1m;
        if (usage.Fast)
        {
            if (price.FastMultiplier is not { } fast)
            {
                return null;
            }

            multiplier = fast;
        }

        if (usage.UsOnly)
        {
            multiplier *= 1.1m;
        }

        return multiplier * ((usage.Input * price.Input)
            + (usage.Output * price.Output)
            + (usage.CacheRead * price.CacheRead)
            + (usage.CacheWrite5m * price.CacheWrite5m)
            + (usage.CacheWrite1h * price.CacheWrite1h)) / _perMillion;
    }

    // OpenAI lists input, cached input and output; agents report no cache writes for these models.
    private static ModelPrice OpenAi(decimal input, decimal cached, decimal output) => new(input, output, cached, input, input);

    [GeneratedRegex(@"(-\d{8})?(-v\d+)?(:\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Suffix();
}
