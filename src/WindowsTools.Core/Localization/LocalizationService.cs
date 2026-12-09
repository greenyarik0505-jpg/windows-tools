using System.Collections.Concurrent;
using System.Globalization;
using WindowsTools.Core.Settings;

namespace WindowsTools.Core.Localization;

/// <summary>
/// Default implementation of <see cref="ILocalizationService"/> backed by <see cref="ISettingsStore"/>.
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    internal const string SettingsSectionId = "localization";
    internal const string DefaultFallbackCulture = "en-US";
    internal const string UkrainianCulture = "uk-UA";

    private readonly ISettingsStore _settingsStore;
    private readonly Func<CultureInfo> _systemCultureAccessor;
    private readonly ConcurrentDictionary<string, IStringResourceProvider> _providers =
        new(StringComparer.OrdinalIgnoreCase);

    private AppLanguage _currentLanguage = AppLanguage.System;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalizationService"/> class.
    /// </summary>
    /// <param name="settingsStore">Settings store for persisting language preference.</param>
    /// <param name="systemCultureAccessor">Optional accessor for the system UI culture.</param>
    public LocalizationService(ISettingsStore settingsStore, Func<CultureInfo>? systemCultureAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);

        _settingsStore = settingsStore;
        _systemCultureAccessor = systemCultureAccessor ?? (static () => CultureInfo.InstalledUICulture);
    }

    /// <inheritdoc />
    public event EventHandler? LanguageChanged;

    /// <inheritdoc />
    public AppLanguage CurrentLanguage => _currentLanguage;

    /// <inheritdoc />
    public string EffectiveCultureName => ResolveCultureName(_currentLanguage);

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore
            .LoadAsync(SettingsSectionId, new LocalizationSettings(), ct)
            .ConfigureAwait(false);

        _currentLanguage = settings.Language;
        ApplyThreadCulture(EffectiveCultureName);
    }

    /// <inheritdoc />
    public async Task SetLanguageAsync(AppLanguage language, CancellationToken ct = default)
    {
        _currentLanguage = language;
        var cultureName = ResolveCultureName(language);
        ApplyThreadCulture(cultureName);

        await _settingsStore
            .SaveAsync(SettingsSectionId, new LocalizationSettings { Language = language }, ct)
            .ConfigureAwait(false);

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void RegisterProvider(IStringResourceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers[provider.Scope] = provider;
    }

    /// <inheritdoc />
    public string GetString(string scope, string key, params object[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var cultureName = EffectiveCultureName;
        string? raw = null;

        if (_providers.TryGetValue(scope, out var provider))
        {
            raw = provider.TryGetString(key, cultureName);
            if (string.IsNullOrEmpty(raw) &&
                !string.Equals(cultureName, DefaultFallbackCulture, StringComparison.OrdinalIgnoreCase))
            {
                raw = provider.TryGetString(key, DefaultFallbackCulture);
            }
        }

        if (string.IsNullOrEmpty(raw))
        {
            return key;
        }

        if (args.Length == 0)
        {
            return raw;
        }

        var culture = CultureInfo.GetCultureInfo(cultureName);
        return string.Format(culture, raw, args);
    }

    private string ResolveCultureName(AppLanguage language) =>
        language switch
        {
            AppLanguage.UkUa => UkrainianCulture,
            AppLanguage.EnUs => DefaultFallbackCulture,
            _ => _systemCultureAccessor().TwoLetterISOLanguageName.Equals("uk", StringComparison.OrdinalIgnoreCase)
                ? UkrainianCulture
                : DefaultFallbackCulture
        };

    private static void ApplyThreadCulture(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }
}
