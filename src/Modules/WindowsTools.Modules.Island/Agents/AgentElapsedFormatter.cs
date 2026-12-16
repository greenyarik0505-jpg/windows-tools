using System.Globalization;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Unit used to show how long an agent has been in its current status.
/// </summary>
public enum AgentElapsedUnit
{
    /// <summary>Less than a second.</summary>
    JustNow = 0,

    /// <summary>Whole seconds.</summary>
    Seconds = 1,

    /// <summary>Whole minutes.</summary>
    Minutes = 2,

    /// <summary>Whole hours.</summary>
    Hours = 3,
}

/// <summary>
/// Formats short "12 s ago" style labels for agent sessions.
/// </summary>
public static class AgentElapsedFormatter
{
    /// <summary>
    /// Picks the unit and the whole value to show for an elapsed time. Negative values count as zero.
    /// </summary>
    /// <param name="elapsed">Elapsed time.</param>
    public static (AgentElapsedUnit Unit, long Value) Bucket(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromSeconds(1))
        {
            return (AgentElapsedUnit.JustNow, 0);
        }

        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return (AgentElapsedUnit.Seconds, (long)elapsed.TotalSeconds);
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return (AgentElapsedUnit.Minutes, (long)elapsed.TotalMinutes);
        }

        return (AgentElapsedUnit.Hours, (long)elapsed.TotalHours);
    }

    /// <summary>
    /// Formats an elapsed time with localized templates.
    /// </summary>
    /// <param name="elapsed">Elapsed time.</param>
    public static string Format(TimeSpan elapsed)
    {
        var (unit, value) = Bucket(elapsed);
        var template = unit switch
        {
            AgentElapsedUnit.Seconds => IslandStrings.Get("Island_Agents_ElapsedSeconds", "{0} s ago"),
            AgentElapsedUnit.Minutes => IslandStrings.Get("Island_Agents_ElapsedMinutes", "{0} min ago"),
            AgentElapsedUnit.Hours => IslandStrings.Get("Island_Agents_ElapsedHours", "{0} h ago"),
            _ => IslandStrings.Get("Island_Agents_ElapsedNow", "just now"),
        };

        // Plain placeholder replacement cannot throw on a malformed translation, unlike string.Format.
        return template.Replace("{0}", value.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
    }

    /// <summary>
    /// Formats the expanded header summary, for example "Waiting: 1 · Working: 2". Zero counts are omitted.
    /// </summary>
    /// <param name="summary">Session counts.</param>
    public static string FormatSummary(AgentSessionSummary summary)
    {
        var parts = new List<string>(3);
        AddPart(parts, summary.Waiting, "Island_Agents_SummaryWaiting", "Waiting: {0}");
        AddPart(parts, summary.Working, "Island_Agents_SummaryWorking", "Working: {0}");
        AddPart(parts, summary.Idle, "Island_Agents_SummaryIdle", "Idle: {0}");
        return string.Join(" · ", parts);
    }

    private static void AddPart(List<string> parts, int count, string key, string fallback)
    {
        if (count <= 0)
        {
            return;
        }

        parts.Add(IslandStrings.Get(key, fallback)
            .Replace("{0}", count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal));
    }
}
