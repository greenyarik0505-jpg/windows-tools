using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WindowsTools.Core.Commands;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Modules.Cleaner.Cleanup;
using WindowsTools.Modules.Cleaner.Uninstaller;
using WindowsTools.Modules.Cleaner.Winget;

namespace WindowsTools.Modules.Cleaner;

/// <summary>
/// Cleaner module providing cache cleanup, app uninstaller with leftovers, and winget updates.
/// </summary>
public sealed class CleanerModule : IModule
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "cleaner";

    private readonly List<IDisposable> _registrations = [];
    private IServiceProvider? _services;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Cleaner",
        Description: "System cleanup, app uninstaller with leftovers, and winget updates.",
        IconGlyph: "\uE74D",
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<CleanupScanner>();
        services.TryAddSingleton<AppUninstallerService>();
        services.TryAddSingleton<WingetUpdateService>();
    }

    /// <summary>
    /// Attaches the built service provider for runtime resolution.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        if (_services is null)
        {
            return;
        }

        var localization = _services.GetRequiredService<ILocalizationService>();
        localization.RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(CleanerModule).Assembly, "WindowsTools.Modules.Cleaner"));

        var winget = _services.GetRequiredService<WingetUpdateService>();
        await winget.InitializeAsync(ct).ConfigureAwait(false);

        var commandRegistry = _services.GetRequiredService<ICommandRegistry>();
        _registrations.Add(commandRegistry.RegisterCommand(new AppCommandDescriptor(
            "cleaner.scan",
            ModuleId,
            localization.GetString(ModuleId, "Cleanup_Title"),
            localization.GetString(ModuleId, "Module_Description"),
            (string[])["clean", "cache", "temp", "winget"],
            scanCt => CleanupScanner.ScanAsync(CleanupScanner.GetDefaultRules(), ct: scanCt))));
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();
        return Task.CompletedTask;
    }
}
