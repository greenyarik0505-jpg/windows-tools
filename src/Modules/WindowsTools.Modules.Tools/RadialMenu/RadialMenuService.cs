using WindowsTools.Core.Commands;

namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Computes radial sector selection from pointer offsets and resolves configured commands.
/// </summary>
public sealed class RadialMenuService
{
    private readonly ICommandRegistry _commandRegistry;
    private readonly List<string> _configuredCommandIds = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="RadialMenuService"/> class.
    /// </summary>
    public RadialMenuService(ICommandRegistry commandRegistry)
    {
        ArgumentNullException.ThrowIfNull(commandRegistry);
        _commandRegistry = commandRegistry;
    }

    /// <summary>
    /// Gets or sets the minimum pointer distance from center (in DIPs) required to select a sector.
    /// </summary>
    public double DeadZoneRadius { get; set; } = 24.0;

    /// <summary>
    /// Replaces the list of command identifiers displayed in the radial menu.
    /// </summary>
    public void SetConfiguredCommands(IEnumerable<string> commandIds)
    {
        ArgumentNullException.ThrowIfNull(commandIds);
        _configuredCommandIds.Clear();
        _configuredCommandIds.AddRange(commandIds);
    }

    /// <summary>
    /// Resolves currently available commands for the radial wheel.
    /// </summary>
    public IReadOnlyList<AppCommandDescriptor> GetActiveItems()
    {
        var all = _commandRegistry.Commands;
        if (_configuredCommandIds.Count == 0)
        {
            return all.Take(8).ToList();
        }

        var map = all.ToDictionary(static c => c.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<AppCommandDescriptor>();
        foreach (var id in _configuredCommandIds)
        {
            if (map.TryGetValue(id, out var cmd))
            {
                result.Add(cmd);
            }
        }

        return result;
    }

    /// <summary>
    /// Determines the zero-based sector index for a pointer offset relative to the wheel center,
    /// or <c>-1</c> if inside the dead zone or when <paramref name="sectorCount"/> is non-positive.
    /// </summary>
    public int HitTestSector(double offsetX, double offsetY, int sectorCount)
    {
        if (sectorCount <= 0)
        {
            return -1;
        }

        var distance = Math.Sqrt((offsetX * offsetX) + (offsetY * offsetY));
        if (distance < DeadZoneRadius)
        {
            return -1;
        }

        // Angle clockwise from 12 o'clock (0..360).
        var radians = Math.Atan2(offsetX, -offsetY);
        var degrees = radians * (180.0 / Math.PI);
        if (degrees < 0)
        {
            degrees += 360.0;
        }

        var sectorAngle = 360.0 / sectorCount;
        var shifted = (degrees + (sectorAngle / 2.0)) % 360.0;
        return (int)(shifted / sectorAngle) % sectorCount;
    }
}
