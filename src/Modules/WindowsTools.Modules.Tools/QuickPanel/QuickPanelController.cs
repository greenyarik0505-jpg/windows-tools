namespace WindowsTools.Modules.Tools.QuickPanel;

/// <summary>
/// Represents a quick toggle item in the Quick Panel.
/// </summary>
public sealed record QuickToggleItem(
    string Id,
    string Title,
    Func<bool> GetState,
    Func<bool, Task> SetState);

/// <summary>
/// Coordinates quick toggles and actions in the Quick Panel.
/// </summary>
public sealed class QuickPanelController
{
    private readonly List<QuickToggleItem> _toggles = [];

    /// <summary>
    /// Registered quick toggles.
    /// </summary>
    public IReadOnlyList<QuickToggleItem> Toggles => _toggles;

    /// <summary>
    /// Registers or replaces a quick toggle item.
    /// </summary>
    public void RegisterToggle(QuickToggleItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _toggles.RemoveAll(t => t.Id == item.Id);
        _toggles.Add(item);
    }

    /// <summary>
    /// Toggles the state of the specified item.
    /// </summary>
    public async Task<bool> ToggleAsync(string id)
    {
        var item = _toggles.FirstOrDefault(t => t.Id == id);
        if (item is null)
        {
            return false;
        }

        var next = !item.GetState();
        await item.SetState(next).ConfigureAwait(false);
        return true;
    }
}
