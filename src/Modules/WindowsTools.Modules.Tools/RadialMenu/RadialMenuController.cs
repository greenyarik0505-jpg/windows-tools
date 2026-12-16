namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Represents an action slot in the radial menu.
/// </summary>
public sealed record RadialAction(string Id, string Title, Action Execute);

/// <summary>
/// Manages radial menu actions and pointer-angle sector selection.
/// </summary>
public sealed class RadialMenuController
{
    private readonly List<RadialAction> _actions = [];

    /// <summary>
    /// Configured radial actions.
    /// </summary>
    public IReadOnlyList<RadialAction> Actions => _actions;

    /// <summary>
    /// Removes all registered actions.
    /// </summary>
    public void ClearActions() => _actions.Clear();

    /// <summary>
    /// Registers an action in the radial menu.
    /// </summary>
    public void RegisterAction(RadialAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _actions.RemoveAll(a => a.Id == action.Id);
        _actions.Add(action);
    }

    /// <summary>
    /// Computes the sector index for a pointer offset from the menu center, or -1 if inside the deadzone.
    /// </summary>
    public static int GetSectorIndex(double dx, double dy, int sectorCount, double deadzoneRadius = 16.0)
    {
        if (sectorCount <= 0)
        {
            return -1;
        }

        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < deadzoneRadius)
        {
            return -1;
        }

        var angle = Math.Atan2(dx, -dy);
        if (angle < 0)
        {
            angle += 2.0 * Math.PI;
        }

        var sectorSize = (2.0 * Math.PI) / sectorCount;
        return Math.Clamp((int)(angle / sectorSize), 0, sectorCount - 1);
    }

    /// <summary>
    /// Executes the action at the sector corresponding to the given pointer offset.
    /// </summary>
    public bool ExecuteAtOffset(double dx, double dy, double deadzoneRadius = 16.0)
    {
        var index = GetSectorIndex(dx, dy, _actions.Count, deadzoneRadius);
        if (index < 0 || index >= _actions.Count)
        {
            return false;
        }

        _actions[index].Execute();
        return true;
    }
}
