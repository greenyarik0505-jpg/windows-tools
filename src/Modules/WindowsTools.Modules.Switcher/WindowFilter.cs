namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Represents a top-level window candidate for the Alt+Tab switcher.
/// </summary>
public sealed record SwitcherWindowItem(
    nint Hwnd,
    string Title,
    string ProcessName,
    bool IsVisible,
    bool IsToolWindow,
    bool IsCloaked,
    bool IsElevated,
    bool IsIconic = false,
    byte[]? IconData = null);

/// <summary>
/// Filters top-level windows to match the system Alt+Tab list and supports title/process search.
/// </summary>
public static class WindowFilter
{
    /// <summary>
    /// Returns only windows that are visible, non-tool, non-cloaked, not minimized, and have a non-empty title.
    /// </summary>
    public static IReadOnlyList<SwitcherWindowItem> FilterAltTabWindows(IEnumerable<SwitcherWindowItem> windows) =>
        windows
            .Where(w => w.IsVisible && !w.IsToolWindow && !w.IsCloaked && !w.IsIconic && !string.IsNullOrWhiteSpace(w.Title))
            .ToList();

    /// <summary>
    /// Filters <paramref name="windows"/> by case-insensitive substring match against title or process name.
    /// </summary>
    public static IReadOnlyList<SwitcherWindowItem> Search(IEnumerable<SwitcherWindowItem> windows, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return windows.ToList();
        }

        var trimmed = query.Trim();
        return windows
            .Where(w =>
                w.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
