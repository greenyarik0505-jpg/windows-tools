using System.Globalization;

namespace WindowsTools.Core.Activities;

/// <summary>
/// Well-known keys for <see cref="ActivityDescriptor.Metadata"/>. All values are culture-invariant strings:
/// integers and decimals use <see cref="CultureInfo.InvariantCulture"/>, timestamps use the round-trip
/// format <c>"O"</c>, flags are <c>"true"</c>/<c>"false"</c>. Read them with <see cref="ActivityMetadata"/>.
/// </summary>
public static class ActivityMetadataKeys
{
    /// <summary>What the activity represents; one of the <see cref="ActivityKinds"/> values.</summary>
    public const string Kind = "kind";

    /// <summary>Agent that runs the session, for example <c>ClaudeCode</c>, <c>Codex</c>, <c>OpenCode</c>.</summary>
    public const string AgentKind = "agent.kind";

    /// <summary>Model identifier of the latest response, for example <c>claude-opus-4</c>.</summary>
    public const string Model = "agent.model";

    /// <summary>Input (prompt) tokens, integer.</summary>
    public const string InputTokens = "tokens.input";

    /// <summary>Output tokens, integer.</summary>
    public const string OutputTokens = "tokens.output";

    /// <summary>Tokens read from the prompt cache, integer.</summary>
    public const string CacheReadTokens = "tokens.cacheRead";

    /// <summary>Tokens written to the prompt cache, integer.</summary>
    public const string CacheWriteTokens = "tokens.cacheWrite";

    /// <summary>When the activity started, round-trip timestamp.</summary>
    public const string StartedAt = "startedAt";

    /// <summary>When the activity last changed <see cref="ActivityState"/>, round-trip timestamp.</summary>
    public const string StateChangedAt = "stateChangedAt";

    /// <summary>Cost in US dollars, decimal.</summary>
    public const string CostUsd = "cost.usd";

    /// <summary>
    /// <c>"true"</c> when <see cref="CostUsd"/> is computed locally from token counts rather than reported by the
    /// agent. Hosts must label such values as estimates.
    /// </summary>
    public const string CostIsEstimate = "cost.isEstimate";

    /// <summary>Number of sessions aggregated by a <see cref="ActivityKinds.DailySummary"/>, integer.</summary>
    public const string SessionCount = "sessions.count";

    /// <summary>Local calendar day a <see cref="ActivityKinds.DailySummary"/> covers, <c>yyyy-MM-dd</c>.</summary>
    public const string SummaryDate = "summary.date";
}

/// <summary>
/// Well-known values of <see cref="ActivityMetadataKeys.Kind"/>.
/// </summary>
public static class ActivityKinds
{
    /// <summary>One live AI agent session.</summary>
    public const string AgentSession = "agent-session";

    /// <summary>
    /// Totals for the current local day that stay published after the counted sessions close.
    /// Publish it with <see cref="ActivityPriority.Low"/> and <see cref="ActivityState.Completed"/> for as long as
    /// the module runs, refresh it with <see cref="IActivityHub.TryUpdate"/> and dispose it in <c>StopAsync</c>.
    /// Hosts that list current events should skip it and show it in a summary area instead.
    /// </summary>
    public const string DailySummary = "daily-summary";
}

/// <summary>
/// Culture-invariant readers for <see cref="ActivityDescriptor.Metadata"/> values.
/// </summary>
public static class ActivityMetadata
{
    /// <summary>Gets a raw metadata value.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="key">Metadata key, usually from <see cref="ActivityMetadataKeys"/>.</param>
    /// <param name="value">The value when present.</param>
    /// <returns><c>true</c> when the key is present.</returns>
    public static bool TryGetString(this ActivityDescriptor activity, string key, out string value)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (activity.Metadata is { } metadata && metadata.TryGetValue(key, out var raw))
        {
            value = raw;
            return true;
        }

        value = string.Empty;
        return false;
    }

    /// <summary>Gets an integer metadata value such as a token counter.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> when the key is present and is a valid invariant integer.</returns>
    public static bool TryGetInt64(this ActivityDescriptor activity, string key, out long value)
    {
        value = 0;
        return activity.TryGetString(key, out var raw) &&
               long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Gets a decimal metadata value such as a cost.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> when the key is present and is a valid invariant decimal.</returns>
    public static bool TryGetDecimal(this ActivityDescriptor activity, string key, out decimal value)
    {
        value = 0;
        return activity.TryGetString(key, out var raw) &&
               decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Gets a timestamp metadata value.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> when the key is present and is a valid round-trip timestamp.</returns>
    public static bool TryGetDateTimeOffset(this ActivityDescriptor activity, string key, out DateTimeOffset value)
    {
        value = default;
        return activity.TryGetString(key, out var raw) &&
               DateTimeOffset.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    /// <summary>Gets a flag metadata value.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="key">Metadata key.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> when the key is present and is <c>"true"</c> or <c>"false"</c>.</returns>
    public static bool TryGetBoolean(this ActivityDescriptor activity, string key, out bool value)
    {
        value = false;
        return activity.TryGetString(key, out var raw) && bool.TryParse(raw, out value);
    }

    /// <summary>Gets whether the activity's <see cref="ActivityMetadataKeys.Kind"/> equals <paramref name="kind"/>.</summary>
    /// <param name="activity">Activity to read.</param>
    /// <param name="kind">Expected kind, usually from <see cref="ActivityKinds"/>.</param>
    /// <returns><c>true</c> when the kinds match (ordinal).</returns>
    public static bool IsKind(this ActivityDescriptor activity, string kind) =>
        activity.TryGetString(ActivityMetadataKeys.Kind, out var raw) &&
        string.Equals(raw, kind, StringComparison.Ordinal);
}
