using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WindowsTools.Core.Commands;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Modules.Capture.Camera;
using WindowsTools.Modules.Capture.Recording;

namespace WindowsTools.Modules.Capture;

/// <summary>
/// Capture module providing screenshots, annotations, OCR/QR, recording, media compression, and camera preview.
/// </summary>
public sealed class CaptureModule : IModule
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "capture";

    private readonly List<IDisposable> _registrations = [];
    private IServiceProvider? _services;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Capture",
        Description: "Screenshots, annotations, OCR/QR, screen recording, media compression, and camera preview.",
        IconGlyph: "\uE722",
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ScreenRecorderController>();
        services.TryAddSingleton<CameraPreviewController>();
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
    public Task StartAsync(CancellationToken ct)
    {
        if (_services is null)
        {
            return Task.CompletedTask;
        }

        var localization = _services.GetRequiredService<ILocalizationService>();
        localization.RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(CaptureModule).Assembly, "WindowsTools.Modules.Capture"));

        var commandRegistry = _services.GetRequiredService<ICommandRegistry>();
        _registrations.Add(commandRegistry.RegisterCommand(new AppCommandDescriptor(
            "capture.screenshot",
            ModuleId,
            localization.GetString(ModuleId, "Screenshot_Title"),
            localization.GetString(ModuleId, "Module_Description"),
            (string[])["screenshot", "capture", "snip"],
            _ => Task.CompletedTask)));

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();

        if (_services?.GetService<CameraPreviewController>() is { } camera)
        {
            camera.CloseAndRelease();
        }

        return Task.CompletedTask;
    }
}
