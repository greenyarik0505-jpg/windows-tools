namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Display and filtering modes for the window switcher.
/// </summary>
public enum SwitcherMode
{
    /// <summary>Every eligible window, one entry per window.</summary>
    AllWindows = 0,
    /// <summary>Only the windows of the foreground application.</summary>
    CurrentAppWindows = 1,
    /// <summary>One entry per application, its windows grouped together.</summary>
    GroupedByApp = 2,
}

/// <summary>
/// Represents a group of windows belonging to the same application.
/// </summary>
/// <param name="AppKey">Stable application key (e.g. process name or AppUserModelID).</param>
/// <param name="Windows">Windows in this group.</param>
public sealed record AppWindowGroup(string AppKey, IReadOnlyList<SwitcherWindowItem> Windows);

/// <summary>
/// Helpers for same-app window filtering and app-level grouping.
/// </summary>
public static class SwitcherGrouping
{
    /// <summary>
    /// Filters <paramref name="windows"/> to only those belonging to <paramref name="processName"/>.
    /// </summary>
    public static IReadOnlyList<SwitcherWindowItem> FilterByProcess(
        IEnumerable<SwitcherWindowItem> windows,
        string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return [];
        }

        return windows
            .Where(w => w.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// Groups <paramref name="windows"/> by <see cref="SwitcherWindowItem.ProcessName"/>.
    /// </summary>
    public static IReadOnlyList<AppWindowGroup> GroupByApp(IEnumerable<SwitcherWindowItem> windows) =>
        windows
            .GroupBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AppWindowGroup(g.Key, g.ToList()))
            .ToList();
}
