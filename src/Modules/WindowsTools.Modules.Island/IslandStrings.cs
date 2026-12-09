using Microsoft.Windows.ApplicationModel.Resources;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Island;

internal static class IslandStrings
{
    public const string Scope = "island";

    private static readonly Lazy<ResourceLoader?> _loader = new(CreateLoader);
    private static ILocalizationService? _localizationService;

    public static void Configure(ILocalizationService? localizationService)
    {
        if (localizationService is null)
        {
            return;
        }

        localizationService.RegisterProvider(
            new ReswStringResourceProvider(Scope, typeof(IslandStrings).Assembly, "WindowsTools.Modules.Island"));
        _localizationService = localizationService;
    }

    public static string Get(string key, string fallback)
    {
        if (_localizationService is not null)
        {
            var resolved = _localizationService.GetString(Scope, key);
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
            return new ResourceLoader(
                ResourceLoader.GetDefaultResourceFilePath(),
                "WindowsTools.Modules.Island/Resources");
        }
        catch (Exception)
        {
            return null;
        }
    }
}
