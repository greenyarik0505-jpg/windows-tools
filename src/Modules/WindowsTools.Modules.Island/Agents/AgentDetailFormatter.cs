using System.Globalization;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Pure localized formatters for the Island AI agent session detail card and daily summary strip.
/// </summary>
public static class AgentDetailFormatter
{
    /// <summary>
    /// Formats a token counter compactly using the current UI culture (for example <c>950</c>, <c>12.3K</c>, <c>1.4M</c>).
    /// </summary>
    /// <param name="count">Token count; negative values clamp to zero.</param>
    public static string FormatCompactCount(long count)
    {
        var value = Math.Max(0, count);
        var culture = CultureInfo.CurrentCulture;
        if (value < 1_000)
        {
            return value.ToString(culture);
        }

        if (value < 1_000_000)
        {
            return $"{(value / 1_000d).ToString(value < 10_000 ? "0.#" : "0", culture)}K";
        }

        return $"{(value / 1_000_000d).ToString("0.#", culture)}M";
    }

    /// <summary>
    /// Formats input, output, and prompt-cache token counts for display.
    /// </summary>
    /// <param name="tokens">Token breakdown.</param>
    public static string FormatTokenBreakdown(AgentTokenBreakdown tokens)
    {
        var template = IslandStrings.Get("Island_Agents_TokensBreakdownFormat", "In: {0} · Out: {1} · Cache: {2}");
        return template
            .Replace("{0}", FormatCompactCount(tokens.Input), StringComparison.Ordinal)
            .Replace("{1}", FormatCompactCount(tokens.Output), StringComparison.Ordinal)
            .Replace("{2}", FormatCompactCount(tokens.CacheTotal), StringComparison.Ordinal);
    }

    /// <summary>
    /// Formats the cache read/write split when cache tokens are present, or <c>null</c> otherwise.
    /// </summary>
    /// <param name="tokens">Token breakdown.</param>
    public static string? FormatCacheSplit(AgentTokenBreakdown tokens)
    {
        if (tokens.CacheTotal <= 0)
        {
            return null;
        }

        var template = IslandStrings.Get("Island_Agents_TokensCacheSplitFormat", "Cache read: {0} · write: {1}");
        return template
            .Replace("{0}", FormatCompactCount(tokens.CacheRead), StringComparison.Ordinal)
            .Replace("{1}", FormatCompactCount(tokens.CacheWrite), StringComparison.Ordinal);
    }

    /// <summary>
    /// Formats a USD cost and marks local estimates explicitly.
    /// </summary>
    /// <param name="costUsd">Cost in US dollars.</param>
    /// <param name="isEstimate">Whether the cost is an estimate computed from token counts.</param>
    public static string FormatCost(decimal costUsd, bool isEstimate)
    {
        var clamped = Math.Max(0m, costUsd);
        var format = clamped is > 0m and < 0.01m ? "0.000" : "0.00";
        var amount = clamped.ToString(format, CultureInfo.CurrentCulture);
        var template = isEstimate
            ? IslandStrings.Get("Island_Agents_CostEstimateFormat", "~${0} (est.)")
            : IslandStrings.Get("Island_Agents_CostExactFormat", "${0}");
        return template.Replace("{0}", amount, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns the localized short status label for an agent state.
    /// </summary>
    /// <param name="status">Agent status.</param>
    public static string FormatStatus(AgentIslandStatus status) => status switch
    {
        AgentIslandStatus.Waiting => IslandStrings.Get("Island_Agents_StatusWaiting", "Waiting"),
        AgentIslandStatus.Working => IslandStrings.Get("Island_Agents_StatusWorking", "Working"),
        AgentIslandStatus.Error => IslandStrings.Get("Island_Agents_StatusError", "Error"),
        _ => IslandStrings.Get("Island_Agents_StatusIdle", "Idle"),
    };

    /// <summary>
    /// Formats the compact daily summary line shown below the agent session list.
    /// </summary>
    /// <param name="summary">Aggregated daily summary.</param>
    public static string FormatDailySummaryText(AgentDailySummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var header = !string.IsNullOrWhiteSpace(summary.Title)
            ? summary.Title
            : summary.IsFromAgentsModule
                ? IslandStrings.Get("Island_Agents_TodayHeader", "Today")
                : IslandStrings.Get("Island_Agents_TodayLiveEstimateHeader", "Today (est.)");

        var parts = new List<string>(3)
        {
            IslandStrings.Get("Island_Agents_TodaySessionsFormat", "{0} sess.")
                .Replace("{0}", summary.SessionCount.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal),
        };

        if (summary.Tokens.HasAny)
        {
            parts.Add(IslandStrings.Get("Island_Agents_TodayTokensFormat", "{0} tok.")
                .Replace("{0}", FormatCompactCount(summary.Tokens.Total), StringComparison.Ordinal));
        }

        if (summary.CostUsd is { } cost)
        {
            parts.Add(FormatCost(cost, summary.CostIsEstimate || !summary.IsFromAgentsModule));
        }

        return $"{header}: {string.Join(" · ", parts)}";
    }
}
