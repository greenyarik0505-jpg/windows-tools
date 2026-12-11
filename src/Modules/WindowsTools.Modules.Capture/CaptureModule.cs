using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Capture.Camera;

namespace WindowsTools.Modules.Capture;

/// <summary>
/// Capture module providing camera preview and screen capture utilities.
/// </summary>
public sealed class CaptureModule : IModule
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "capture";

    private readonly Lock _trayGate = new();
    private IServiceProvider? _services;
    private IDisposable? _traySectionRegistration;
    private EventHandler? _languageChangedHandler;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Capture",
        Description: "Screenshots, screen recording, OCR, and camera preview.",
        IconGlyph: "\uE722",
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICameraDeviceProvider, WindowsCameraDeviceProvider>();
        services.TryAddSingleton<CameraPreviewController>();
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

        var camera = _services.GetRequiredService<CameraPreviewController>();
        var trayHost = _services.GetRequiredService<ITrayHost>();
        RegisterSection(trayHost, camera, localization);

        _languageChangedHandler = (_, _) => RegisterSection(trayHost, camera, localization);
        localization.LanguageChanged += _languageChangedHandler;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        if (_languageChangedHandler is not null &&
            _services?.GetService<ILocalizationService>() is { } localization)
        {
            localization.LanguageChanged -= _languageChangedHandler;
            _languageChangedHandler = null;
        }

        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = null;
        }

        if (_services?.GetService<CameraPreviewController>() is { } camera)
        {
            camera.StopPreview();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Attaches the built service provider.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    private void RegisterSection(
        ITrayHost trayHost,
        CameraPreviewController camera,
        ILocalizationService localization)
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                localization.GetString(ModuleId, "Capture_Title"),
                Order: 20,
                () => BuildFlyoutContent(camera, localization)));
        }
    }

    private static StackPanel BuildFlyoutContent(
        CameraPreviewController camera,
        ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 8 };
        var mirrorCheck = new CheckBox
        {
            Content = localization.GetString(ModuleId, "Camera_Mirror"),
            IsChecked = camera.IsMirrored
        };
        mirrorCheck.Checked += (_, _) => camera.IsMirrored = true;
        mirrorCheck.Unchecked += (_, _) => camera.IsMirrored = false;

        var toggleBtn = new Button
        {
            Content = localization.GetString(
                ModuleId,
                camera.IsPreviewActive ? "Camera_Stop" : "Camera_Start"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        toggleBtn.Click += async (_, _) =>
        {
            if (camera.IsPreviewActive)
            {
                camera.StopPreview();
            }
            else
            {
                var devices = await camera.GetDevicesAsync();
                if (devices.Count > 0)
                {
                    camera.StartPreview(devices[0].Id);
                }
            }

            toggleBtn.Content = localization.GetString(
                ModuleId,
                camera.IsPreviewActive ? "Camera_Stop" : "Camera_Start");
        };

        panel.Children.Add(mirrorCheck);
        panel.Children.Add(toggleBtn);
        return panel;
    }
}
