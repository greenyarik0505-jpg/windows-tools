namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Loads process icons and caches them by process name.
/// </summary>
public sealed class ProcessIconService : IIconService
{
    private readonly Dictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public byte[]? GetProcessIcon(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return null;
        }

        if (_cache.TryGetValue(processName, out var cached))
        {
            return cached;
        }

        // Icon loading via SHGetFileInfo is not yet wired up because CsWin32 does not
        // generate a usable binding for SHFILEINFO (it contains TCHAR arrays).
        // Once CsWin32 support is available, implement loading here and cache the result.
        _cache[processName] = null;
        return null;
    }
}
