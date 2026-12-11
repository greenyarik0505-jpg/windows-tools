using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Display.Brightness;

namespace WindowsTools.Modules.Display;

/// <summary>
/// Display module: per-monitor brightness and power in the tray flyout.
/// </summary>
public sealed class DisplayModule : IModule, IDisposable
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "display";

    private const int _trayOrder = 20;

    private readonly ILocalizationService _localization;
    private readonly ITrayHost _trayHost;
    private readonly ILogger _logger;
    private readonly MonitorBrightnessService _brightness;
    private readonly Lock _gate = new();

    private CancellationTokenSource? _lifetime;
    private IDisposable? _traySection;
    private EventHandler? _languageChangedHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplayModule"/> class with the real Windows back ends.
    /// </summary>
    public DisplayModule(
        ILocalizationService localization,
        ITrayHost trayHost,
        ILogger<DisplayModule>? logger = null)
        : this(
            localization,
            trayHost,
            new DisplayMonitorInterop(),
            new InternalPanelBrightnessInterop(),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplayModule"/> class with explicit back ends (used by tests).
    /// </summary>
    public DisplayModule(
        ILocalizationService localization,
        ITrayHost trayHost,
        IDisplayMonitorInterop monitors,
        IInternalPanelBrightnessInterop internalPanel,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(trayHost);

        _localization = localization;
        _trayHost = trayHost;
        _logger = logger ?? NullLogger.Instance;
        _brightness = new MonitorBrightnessService(monitors, internalPanel);

        // Registered up front because the settings window reads Metadata while the module is still stopped.
        _localization.RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(DisplayModule).Assembly, "WindowsTools.Modules.Display"));
    }

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        _localization.GetString(ModuleId, "Module_Name"),
        _localization.GetString(ModuleId, "Module_Description"),
        IconGlyph: "",
        EnabledByDefault: true);

    /// <summary>
    /// Gets the brightness service; exposed so brightness hotkeys can call <see cref="MonitorBrightnessService.StepAllAsync"/>.
    /// </summary>
    public MonitorBrightnessService Brightness => _brightness;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _lifetime = new CancellationTokenSource();
        }

        RegisterTraySection();
        _languageChangedHandler = (_, _) => RegisterTraySection();
        _localization.LanguageChanged += _languageChangedHandler;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        if (_languageChangedHandler is not null)
        {
            _localization.LanguageChanged -= _languageChangedHandler;
            _languageChangedHandler = null;
        }

        lock (_gate)
        {
            _traySection?.Dispose();
            _traySection = null;

            // Stops slider writes and monitor reads that are still queued.
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        _brightness.Dispose();
    }

    private void RegisterTraySection()
    {
        lock (_gate)
        {
            if (_lifetime is null)
            {
                return;
            }

            var token = _lifetime.Token;
            _traySection?.Dispose();
            _traySection = _trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                _localization.GetString(ModuleId, "Flyout_Title"),
                _trayOrder,
                () => DisplayFlyoutView.Build(_brightness, _localization, _logger, token)));
        }
    }
}
