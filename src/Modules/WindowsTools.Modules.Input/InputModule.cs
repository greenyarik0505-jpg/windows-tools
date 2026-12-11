using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Input module: focus follows mouse and pointer acceleration.
/// </summary>
public sealed class InputModule : IModule, IModuleSettingsProvider
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "input";

    private const string _settingsSection = "input";

    private IServiceProvider? _services;
    private InputSettings? _settings;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Input",
        Description: "Mouse and keyboard helpers.",
        IconGlyph: "\uE961",
        EnabledByDefault: false);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<PointerAccelerationService>();
        services.TryAddSingleton<FocusFollowsMouseService>();
        services.TryAddSingleton<CloseProtectionService>();
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve services during lifecycle calls.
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

        _services.GetRequiredService<ILocalizationService>().RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(InputModule).Assembly, "WindowsTools.Modules.Input"));

        _settings = await _services
            .GetRequiredService<ISettingsStore>()
            .LoadAsync(_settingsSection, new InputSettings(), ct)
            .ConfigureAwait(false);

        Apply(_settings);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _services?.GetService<PointerAccelerationService>()?.Restore();
        _services?.GetService<FocusFollowsMouseService>()?.Stop();
        _services?.GetService<CloseProtectionService>()?.Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public object CreateSettingsContent()
    {
        if (_services is null || _settings is null)
        {
            throw new InvalidOperationException("The Input module is not running.");
        }

        return new InputSettingsView(
            _settings,
            ApplyAndSaveAsync,
            _services.GetRequiredService<ILocalizationService>()).Create();
    }

    private void Apply(InputSettings settings)
    {
        if (_services is null)
        {
            return;
        }

        var acceleration = _services.GetRequiredService<PointerAccelerationService>();
        if (settings.DisablePointerAcceleration)
        {
            acceleration.Apply();
        }
        else
        {
            acceleration.Restore();
        }

        var focusFollowsMouse = _services.GetRequiredService<FocusFollowsMouseService>();
        if (settings.FocusFollowsMouse)
        {
            focusFollowsMouse.Start();
        }
        else
        {
            focusFollowsMouse.Stop();
        }

        var closeProtection = _services.GetRequiredService<CloseProtectionService>();
        if (settings.CloseProtection)
        {
            closeProtection.Start();
        }
        else
        {
            closeProtection.Stop();
        }
    }

    private async Task ApplyAndSaveAsync(InputSettings settings)
    {
        Apply(settings);
        if (_services is not null)
        {
            await _services.GetRequiredService<ISettingsStore>()
                .SaveAsync(_settingsSection, settings)
                .ConfigureAwait(false);
        }
    }
}
