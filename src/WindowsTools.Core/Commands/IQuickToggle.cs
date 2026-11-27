namespace WindowsTools.Core.Commands;

/// <summary>
/// Represents a single-click system or module toggle hosted on the Quick Panel.
/// </summary>
public interface IQuickToggle
{
    /// <summary>
    /// Gets the stable toggle identifier.
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Gets the localized display title.
    /// </summary>
    string Title { get; }

    /// <summary>
    /// Gets an optional Segoe Fluent Icons glyph.
    /// </summary>
    string? IconGlyph { get; }

    /// <summary>
    /// Reads the current live state of the toggle.
    /// </summary>
    Task<bool> GetIsActiveAsync(CancellationToken ct = default);

    /// <summary>
    /// Toggles or sets the active state.
    /// </summary>
    Task<bool> SetActiveAsync(bool active, CancellationToken ct = default);
}

/// <summary>
/// Registry of quick toggles contributed by Core and enabled modules.
/// </summary>
public interface IQuickToggleRegistry
{
    /// <summary>
    /// Occurs when registered toggles change.
    /// </summary>
    event EventHandler? TogglesChanged;

    /// <summary>
    /// Gets all registered quick toggles.
    /// </summary>
    IReadOnlyList<IQuickToggle> Toggles { get; }

    /// <summary>
    /// Registers a quick toggle. Dispose the returned handle to unregister.
    /// </summary>
    IDisposable RegisterToggle(IQuickToggle toggle);
}

/// <summary>
/// Default thread-safe implementation of <see cref="IQuickToggleRegistry"/>.
/// </summary>
public sealed class QuickToggleRegistry : IQuickToggleRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IQuickToggle> _toggles = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public event EventHandler? TogglesChanged;

    /// <inheritdoc />
    public IReadOnlyList<IQuickToggle> Toggles
    {
        get
        {
            lock (_gate)
            {
                return [.. _toggles.Values];
            }
        }
    }

    /// <inheritdoc />
    public IDisposable RegisterToggle(IQuickToggle toggle)
    {
        ArgumentNullException.ThrowIfNull(toggle);
        ArgumentException.ThrowIfNullOrWhiteSpace(toggle.Id);

        lock (_gate)
        {
            if (!_toggles.TryAdd(toggle.Id, toggle))
            {
                throw new InvalidOperationException($"Quick toggle '{toggle.Id}' is already registered.");
            }
        }

        TogglesChanged?.Invoke(this, EventArgs.Empty);
        return new ToggleRegistration(this, toggle.Id);
    }

    private void Unregister(string id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _toggles.Remove(id);
        }

        if (removed)
        {
            TogglesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class ToggleRegistration(QuickToggleRegistry registry, string id) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                registry.Unregister(id);
            }
        }
    }
}
