using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Companion;

/// <summary>Expressive mood state rendered by the Island Companion character.</summary>
public enum CompanionMood
{
    /// <summary>Calm breathing idle state.</summary>
    Idle = 0,
    /// <summary>Friendly greeting wave on activation or manual wave.</summary>
    Greeting = 1,
    /// <summary>Focused state when a timer or background task is active.</summary>
    Focused = 2,
    /// <summary>Attentive curiosity when an external module waits for user action.</summary>
    Curious = 3,
    /// <summary>Cheerful bounce when a task completes.</summary>
    Celebrating = 4,
    /// <summary>Alert posture when an error activity is reported.</summary>
    Concerned = 5
}

/// <summary>Persisted toggle settings for Island Companion (disabled by default).</summary>
public sealed class CompanionSettings
{
    /// <summary>Gets or sets whether Companion is enabled.</summary>
    public bool Enabled { get; set; }
}

/// <summary>Immutable state snapshot describing Companion's current mood and localized message.</summary>
public sealed record CompanionSnapshot(bool Enabled, bool SuppressedByFullscreen, CompanionMood Mood, string HeadlineKey, string DefaultHeadline);

/// <summary>Pure mood evaluator reacting to system activities and fullscreen focus.</summary>
public static class CompanionEvaluator
{
    /// <summary>Computes the next <see cref="CompanionMood"/> and status key without side effects.</summary>
    public static CompanionSnapshot Evaluate(
        bool enabled,
        bool isFullscreen,
        bool greetingActive,
        IReadOnlyList<ActivityDescriptor> externalActivities)
    {
        ArgumentNullException.ThrowIfNull(externalActivities);
        if (!enabled || isFullscreen)
        {
            return new CompanionSnapshot(enabled, isFullscreen, CompanionMood.Idle, "Island_Companion_Idle", "Quietly watching");
        }

        if (externalActivities.Any(a => a.State == ActivityState.Error))
        {
            return new CompanionSnapshot(true, false, CompanionMood.Concerned, "Island_Companion_Error", "Something needs a look");
        }

        if (externalActivities.Any(a => a.State == ActivityState.Completed))
        {
            return new CompanionSnapshot(true, false, CompanionMood.Celebrating, "Island_Companion_Done", "Nice work!");
        }

        if (externalActivities.Any(a => a.State == ActivityState.WaitingForUser))
        {
            return new CompanionSnapshot(true, false, CompanionMood.Curious, "Island_Companion_Waiting", "Waiting on you");
        }

        if (greetingActive)
        {
            return new CompanionSnapshot(true, false, CompanionMood.Greeting, "Island_Companion_Greeting", "Hey! Ready when you are");
        }

        if (externalActivities.Any(a => a.State == ActivityState.Active))
        {
            return new CompanionSnapshot(true, false, CompanionMood.Focused, "Island_Companion_Active", "In the flow");
        }

        return new CompanionSnapshot(true, false, CompanionMood.Idle, "Island_Companion_Idle", "Quietly watching");
    }
}
