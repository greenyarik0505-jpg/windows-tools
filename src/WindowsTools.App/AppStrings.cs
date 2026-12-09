using Microsoft.Windows.ApplicationModel.Resources;
using WindowsTools.Core.Localization;

namespace WindowsTools.App;

internal static class AppStrings
{
    public const string AppScope = "app";

    private static readonly Lazy<ResourceLoader?> _loader = new(CreateLoader);
    private static ILocalizationService? _localizationService;

    public static void Configure(ILocalizationService localizationService)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        localizationService.RegisterProvider(
            new ReswStringResourceProvider(AppScope, typeof(AppStrings).Assembly, "WindowsTools.App"));
        _localizationService = localizationService;
    }

    public static string Get(string key, string fallback)
    {
        if (_localizationService is not null)
        {
            var resolved = _localizationService.GetString(AppScope, key);
            if (!string.Equals(resolved, key, StringComparison.Ordinal))
            {
                return resolved;
            }
        }

        try
        {
            var value = _loader.Value?.GetString(key);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }
        catch (Exception)
        {
            return fallback;
        }
    }

    private static ResourceLoader? CreateLoader()
    {
        try
        {
            return new ResourceLoader();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
