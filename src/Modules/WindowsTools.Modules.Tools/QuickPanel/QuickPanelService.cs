using Microsoft.Win32;
using WindowsTools.Core.Commands;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Tools.QuickPanel;

/// <summary>
/// Persisted configuration for Quick Panel item ordering and visibility.
/// </summary>
public sealed class QuickPanelSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets ordered toggle identifiers shown on the Quick Panel.
    /// </summary>
    public List<string> OrderedToggleIds { get; set; } = [];
}

/// <summary>
/// Manages configurable ordering of quick toggles contributed through <see cref="IQuickToggleRegistry"/>.
/// </summary>
public sealed class QuickPanelService
{
    private const string _settingsSection = "tools.quick-panel";

    private readonly IQuickToggleRegistry _registry;
    private readonly ISettingsStore _settingsStore;
    private QuickPanelSettings _settings = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="QuickPanelService"/> class.
    /// </summary>
    public QuickPanelService(IQuickToggleRegistry registry, ISettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(settingsStore);
        _registry = registry;
        _settingsStore = settingsStore;
    }

    /// <summary>
    /// Loads saved panel ordering from <see cref="ISettingsStore"/>.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _settings = await _settingsStore
            .LoadAsync(_settingsSection, new QuickPanelSettings(), ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Returns registered toggles ordered according to user configuration.
    /// </summary>
    public IReadOnlyList<IQuickToggle> GetOrderedToggles()
    {
        var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _settings.OrderedToggleIds.Count; i++)
        {
            orderMap[_settings.OrderedToggleIds[i]] = i;
        }

        return _registry.Toggles
            .OrderBy(t => orderMap.TryGetValue(t.Id, out var index) ? index : int.MaxValue)
            .ThenBy(static t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Saves a custom ordering of quick toggle identifiers.
    /// </summary>
    public async Task SaveOrderAsync(IEnumerable<string> orderedIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orderedIds);
        _settings = new QuickPanelSettings { OrderedToggleIds = [.. orderedIds] };
        await _settingsStore.SaveAsync(_settingsSection, _settings, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Quick toggle that reads and updates the Windows apps dark theme registry value.
/// </summary>
public sealed class WindowsDarkThemeToggle : IQuickToggle
{
    private const string _personalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string _appsUseLightTheme = "AppsUseLightTheme";

    /// <inheritdoc />
    public string Id => "tools.quick.dark-theme";

    /// <inheritdoc />
    public string Title => "Dark Mode";

    /// <inheritdoc />
    public string? IconGlyph => "\uE790";

    /// <inheritdoc />
    public Task<bool> GetIsActiveAsync(CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_personalizeKey, writable: false);
        var value = key?.GetValue(_appsUseLightTheme);
        var isDark = value is int intVal && intVal == 0;
        return Task.FromResult(isDark);
    }

    /// <inheritdoc />
    public Task<bool> SetActiveAsync(bool active, CancellationToken ct = default)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_personalizeKey, writable: true);
        key?.SetValue(_appsUseLightTheme, active ? 0 : 1, RegistryValueKind.DWord);
        return Task.FromResult(active);
    }
}
