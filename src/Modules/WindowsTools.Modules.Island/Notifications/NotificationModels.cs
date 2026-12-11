namespace WindowsTools.Modules.Island.Notifications;

/// <summary>Access grant status reported by Windows user notification listener.</summary>
public enum NotificationAccessState
{
    /// <summary>Permission has not yet been requested.</summary>
    Unspecified = 0,
    /// <summary>User granted access to read toast notifications.</summary>
    Allowed = 1,
    /// <summary>User explicitly denied notification listener access.</summary>
    Denied = 2,
    /// <summary>Notification listener API is unavailable in this environment.</summary>
    Unsupported = 3
}

/// <summary>Normalized Windows toast notification displayed by Island.</summary>
public sealed record SystemNotificationItem(uint Id, string AppId, string AppName, string Title, string Body, DateTimeOffset ReceivedAtUtc);

/// <summary>Persisted settings for Island system notifications.</summary>
public sealed class IslandNotificationSettings
{
    /// <summary>Gets or sets whether Windows notifications appear in Island.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Gets or sets whether Windows Focus / Do Not Disturb suppresses Island notifications.</summary>
    public bool RespectDoNotDisturb { get; set; } = true;
    /// <summary>Gets or sets excluded app names or AppUserModelIds.</summary>
    public List<string> ExcludedApps { get; set; } = [];
}

/// <summary>Source abstraction over Windows notification listener and Do Not Disturb state.</summary>
public interface ISystemNotificationSource : IAsyncDisposable
{
    /// <summary>Raised when notifications change or Do Not Disturb status toggles.</summary>
    event EventHandler? Changed;
    /// <summary>Returns current access permission status.</summary>
    NotificationAccessState GetAccessState();
    /// <summary>Requests user permission to read notifications if supported.</summary>
    Task<NotificationAccessState> RequestAccessAsync(CancellationToken ct);
    /// <summary>Returns whether Windows Focus / Do Not Disturb or fullscreen busy mode is active.</summary>
    bool IsDoNotDisturbActive();
    /// <summary>Reads current toast notifications newest-first.</summary>
    Task<IReadOnlyList<SystemNotificationItem>> GetNotificationsAsync(CancellationToken ct);
    /// <summary>Starts listening for system notifications.</summary>
    Task StartAsync(CancellationToken ct);
    /// <summary>Stops listening and detaches all system event handlers.</summary>
    Task StopAsync(CancellationToken ct);
}

/// <summary>Pure filtering helpers for system notifications and app exclusion lists.</summary>
public static class NotificationFilterEngine
{
    /// <summary>Parses a comma- or newline-separated exclusion filter string into distinct trimmed tokens.</summary>
    public static List<string> ParseExcludedTokens(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split([',', '\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Distinct(StringComparer.OrdinalIgnoreCase)
                 .ToList();

    /// <summary>Returns <see langword="true"/> when a notification passes enabled, DND, and app filter checks.</summary>
    public static bool ShouldDisplay(SystemNotificationItem item, IslandNotificationSettings settings, bool isDoNotDisturbActive)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || (settings.RespectDoNotDisturb && isDoNotDisturbActive))
        {
            return false;
        }

        return !settings.ExcludedApps.Any(t =>
            !string.IsNullOrWhiteSpace(t) &&
            (item.AppName.Contains(t, StringComparison.OrdinalIgnoreCase) || item.AppId.Contains(t, StringComparison.OrdinalIgnoreCase)));
    }
}
