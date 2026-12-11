using System.Collections.Frozen;

namespace WindowsTools.Core.Activities;

/// <summary>
/// Priority tier used by Island and activity hosts to choose the primary displayed activity.
/// </summary>
public enum ActivityPriority
{
    /// <summary>
    /// Background informational activity.
    /// </summary>
    Low = 0,

    /// <summary>
    /// Standard user-visible activity.
    /// </summary>
    Normal = 1,

    /// <summary>
    /// Elevated activity such as active AI agent sessions or live recording.
    /// </summary>
    High = 2,

    /// <summary>
    /// Urgent activity requiring user attention.
    /// </summary>
    Critical = 3
}

/// <summary>
/// Lifecycle state of an activity published to <see cref="IActivityHub"/>.
/// </summary>
public enum ActivityState
{
    /// <summary>
    /// Activity is currently running or playing.
    /// </summary>
    Active = 0,

    /// <summary>
    /// Activity is paused waiting for user input or approval.
    /// </summary>
    WaitingForUser = 1,

    /// <summary>
    /// Activity completed recently.
    /// </summary>
    Completed = 2,

    /// <summary>
    /// Activity encountered an error.
    /// </summary>
    Error = 3
}

/// <summary>
/// Describes an activity published by a module for display in Island or other surfaces.
/// </summary>
/// <param name="Id">Activity identifier scoped to <paramref name="ModuleId"/>.</param>
/// <param name="ModuleId">Identifier of the owning module.</param>
/// <param name="Title">Localized primary label.</param>
/// <param name="Subtitle">Optional localized secondary status text.</param>
/// <param name="IconGlyph">Optional Segoe Fluent Icons glyph.</param>
/// <param name="Priority">Display priority.</param>
/// <param name="State">Current activity state.</param>
/// <param name="Progress">Optional normalized progress in [0, 1].</param>
/// <param name="CreateExpandedContent">Optional factory creating a UI element for the expanded Island card.</param>
/// <param name="OnPrimaryAction">Optional callback invoked when the user activates the activity.</param>
/// <param name="Metadata">
/// Optional structured, culture-invariant values keyed by <see cref="ActivityMetadataKeys"/> so hosts do not parse
/// the localized <paramref name="Subtitle"/>. The descriptor stores an immutable copy.
/// </param>
/// <remarks>
/// Equality compares <see cref="Metadata"/> by content, so a publisher can skip unchanged snapshots with <c>==</c>.
/// </remarks>
public sealed record ActivityDescriptor(
    string Id,
    string ModuleId,
    string Title,
    string? Subtitle = null,
    string? IconGlyph = null,
    ActivityPriority Priority = ActivityPriority.Normal,
    ActivityState State = ActivityState.Active,
    double? Progress = null,
    Func<object>? CreateExpandedContent = null,
    Action? OnPrimaryAction = null,
    IReadOnlyDictionary<string, string>? Metadata = null)
{
    /// <summary>
    /// Gets an immutable copy of the structured metadata, or <c>null</c> when none was provided.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init => field = Freeze(value); } = Freeze(Metadata);

    /// <inheritdoc />
    // Hand-written because the synthesized equality compares the dictionary by reference.
    // Keep in sync with the positional parameters above.
    public bool Equals(ActivityDescriptor? other) =>
        other is not null &&
        string.Equals(Id, other.Id, StringComparison.Ordinal) &&
        string.Equals(ModuleId, other.ModuleId, StringComparison.Ordinal) &&
        string.Equals(Title, other.Title, StringComparison.Ordinal) &&
        string.Equals(Subtitle, other.Subtitle, StringComparison.Ordinal) &&
        string.Equals(IconGlyph, other.IconGlyph, StringComparison.Ordinal) &&
        Priority == other.Priority &&
        State == other.State &&
        Nullable.Equals(Progress, other.Progress) &&
        Equals(CreateExpandedContent, other.CreateExpandedContent) &&
        Equals(OnPrimaryAction, other.OnPrimaryAction) &&
        MetadataEquals(Metadata, other.Metadata);

    /// <inheritdoc />
    // A subset of the compared members is enough: equal descriptors still produce equal hashes.
    public override int GetHashCode() =>
        HashCode.Combine(Id, ModuleId, Title, Subtitle, Priority, State, Progress, Metadata?.Count ?? -1);

    private static FrozenDictionary<string, string>? Freeze(IReadOnlyDictionary<string, string>? metadata) =>
        metadata switch
        {
            null => null,
            FrozenDictionary<string, string> frozen when frozen.Comparer == StringComparer.Ordinal => frozen,
            _ => metadata.ToFrozenDictionary(StringComparer.Ordinal),
        };

    private static bool MetadataEquals(IReadOnlyDictionary<string, string>? left, IReadOnlyDictionary<string, string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var otherValue) || !string.Equals(value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Aggregates live module activities ordered by priority so Island can display them without module coupling.
/// </summary>
public interface IActivityHub
{
    /// <summary>
    /// Occurs when an activity is published, updated, or removed.
    /// Handlers run synchronously on the caller's thread and must marshal to their own UI dispatcher when needed.
    /// </summary>
    event EventHandler? ActivitiesChanged;

    /// <summary>
    /// Gets all active activities ordered from highest to lowest display priority.
    /// </summary>
    IReadOnlyList<ActivityDescriptor> Activities { get; }

    /// <summary>
    /// Gets the highest-priority activity, or <c>null</c> when none are active.
    /// </summary>
    ActivityDescriptor? PrimaryActivity { get; }

    /// <summary>
    /// Publishes or replaces an activity. Disposing the returned handle removes only that publication.
    /// </summary>
    /// <param name="activity">Activity descriptor.</param>
    IDisposable Publish(ActivityDescriptor activity);

    /// <summary>
    /// Publishes or updates an activity in place.
    /// </summary>
    /// <param name="activity">Updated activity descriptor.</param>
    void Update(ActivityDescriptor activity);

    /// <summary>
    /// Updates an activity only while it is still published, matched by module and activity identifiers.
    /// </summary>
    /// <remarks>
    /// Use this from background callbacks that can race with removal (timer ticks, media events):
    /// unlike <see cref="Update"/>, it never re-adds an activity that was already removed.
    /// </remarks>
    /// <param name="activity">Updated activity descriptor.</param>
    /// <returns><c>true</c> when the activity existed and was updated; otherwise <c>false</c>.</returns>
    bool TryUpdate(ActivityDescriptor activity);

    /// <summary>
    /// Removes activities matching <paramref name="activityId"/> if present.
    /// </summary>
    /// <param name="activityId">Activity identifier.</param>
    void Remove(string activityId);

    /// <summary>
    /// Removes a module-scoped activity if present.
    /// </summary>
    /// <param name="moduleId">Owning module identifier.</param>
    /// <param name="activityId">Activity identifier.</param>
    void Remove(string moduleId, string activityId);
}
