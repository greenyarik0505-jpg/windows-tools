using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Display.Bluetooth;
using WindowsTools.Modules.Display.Brightness;
using WindowsTools.Modules.Display.Hdr;

namespace WindowsTools.Modules.Display;

/// <summary>
/// Display module: per-monitor brightness and power in the tray flyout, extra brightness on HDR displays, and the
/// optional "turn off Bluetooth while the PC sleeps" setting.
/// </summary>
public sealed partial class DisplayModule : IModule, IModuleSettingsProvider, IDisposable
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "display";

    private const string _settingsSection = "display";
    private const int _trayOrder = 20;

    private readonly ILocalizationService _localization;
    private readonly ITrayHost _trayHost;
    private readonly ISettingsStore _settingsStore;
    private readonly ISuspendResumeNotifier _suspendResume;
    private readonly IBluetoothRadioInterop _bluetoothRadio;
    private readonly ILogger _logger;
    private readonly MonitorBrightnessService _brightness;
    private readonly BluetoothSleepCoordinator _bluetoothSleep;
    private readonly HdrBoostController _hdrBoost;
    private readonly Lock _gate = new();

    private DisplaySettings _settings = new();
    private CancellationTokenSource? _lifetime;
    private IDisposable? _traySection;
    private IDisposable? _sleepSubscription;
    private EventHandler? _languageChangedHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplayModule"/> class with the real Windows back ends.
    /// </summary>
    public DisplayModule(
        ILocalizationService localization,
        ITrayHost trayHost,
        ISettingsStore settingsStore,
        ILogger<DisplayModule>? logger = null)
        : this(
            localization,
            trayHost,
            settingsStore,
            new DisplayMonitorInterop(),
            new InternalPanelBrightnessInterop(),
            new SuspendResumeNotifier(),
            new BluetoothRadioInterop(),
            new HdrDisplayInterop(),
            new ScreenColorGainInterop(),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplayModule"/> class with explicit back ends (used by tests).
    /// </summary>
    public DisplayModule(
        ILocalizationService localization,
        ITrayHost trayHost,
        ISettingsStore settingsStore,
        IDisplayMonitorInterop monitors,
        IInternalPanelBrightnessInterop internalPanel,
        ISuspendResumeNotifier suspendResume,
        IBluetoothRadioInterop bluetoothRadio,
        IHdrDisplayInterop hdrDisplays,
        IScreenColorGainInterop screenGain,
        ILogger? logger = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(trayHost);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(suspendResume);
        ArgumentNullException.ThrowIfNull(bluetoothRadio);

        _localization = localization;
        _trayHost = trayHost;
        _settingsStore = settingsStore;
        _suspendResume = suspendResume;
        _bluetoothRadio = bluetoothRadio;
        _logger = logger ?? NullLogger.Instance;
        _brightness = new MonitorBrightnessService(monitors, internalPanel);
        _bluetoothSleep = new BluetoothSleepCoordinator(bluetoothRadio);
        _hdrBoost = new HdrBoostController(hdrDisplays, screenGain, suspendResume, time, _logger);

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
    /// Gets whether the module is currently listening for sleep and wake notifications.
    /// </summary>
    public bool IsListeningForSleep
    {
        get
        {
            lock (_gate)
            {
                return _sleepSubscription is not null;
            }
        }
    }

    /// <summary>
    /// Gets the brightness service; exposed so brightness hotkeys can call <see cref="MonitorBrightnessService.StepAllAsync"/>.
    /// </summary>
    public MonitorBrightnessService Brightness => _brightness;

    /// <summary>
    /// Gets the HDR extra brightness controller. The boost is off by default and is never restored on start.
    /// </summary>
    public HdrBoostController HdrBoost => _hdrBoost;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        var settings = await _settingsStore.LoadAsync(_settingsSection, new DisplaySettings(), ct).ConfigureAwait(false);

        lock (_gate)
        {
            _settings = settings;
            _lifetime = new CancellationTokenSource();
        }

        RegisterTraySection();
        _languageChangedHandler = (_, _) => RegisterTraySection();
        _localization.LanguageChanged += _languageChangedHandler;

        UpdateSleepSubscription(settings.TurnOffBluetoothDuringSleep);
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

            _sleepSubscription?.Dispose();
            _sleepSubscription = null;

            // Stops slider writes and monitor reads that are still queued.
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
        }

        // A disabled module must not leave the screen boosted.
        _hdrBoost.Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public object CreateSettingsContent() =>
        DisplaySettingsView.Build(
            _localization,
            _bluetoothRadio,
            CurrentSettings().TurnOffBluetoothDuringSleep,
            SetTurnOffBluetoothDuringSleepAsync,
            CurrentLifetimeToken());

    /// <summary>
    /// Turns the "Bluetooth off while sleeping" option on or off, saves it, and starts or stops listening for sleep.
    /// </summary>
    public async Task SetTurnOffBluetoothDuringSleepAsync(bool isEnabled)
    {
        var settings = CurrentSettings();
        settings.TurnOffBluetoothDuringSleep = isEnabled;
        UpdateSleepSubscription(isEnabled);
        await _settingsStore.SaveAsync(_settingsSection, settings).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        _brightness.Dispose();
        _bluetoothSleep.Dispose();
        _hdrBoost.Dispose();
    }

    private DisplaySettings CurrentSettings()
    {
        lock (_gate)
        {
            return _settings;
        }
    }

    private CancellationToken CurrentLifetimeToken()
    {
        lock (_gate)
        {
            return _lifetime?.Token ?? new CancellationToken(canceled: true);
        }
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
                () => DisplayFlyoutView.Build(_brightness, _hdrBoost, _localization, _logger, token)));
        }
    }

    private void UpdateSleepSubscription(bool isEnabled)
    {
        lock (_gate)
        {
            if (!isEnabled || _lifetime is null)
            {
                _sleepSubscription?.Dispose();
                _sleepSubscription = null;
                return;
            }

            if (_sleepSubscription is not null)
            {
                return;
            }

            try
            {
                _sleepSubscription = _suspendResume.Subscribe(_bluetoothSleep.HandleTransition);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                LogSleepSubscriptionFailed(_logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not subscribe to sleep notifications; Bluetooth will not be switched off during sleep.")]
    private static partial void LogSleepSubscriptionFailed(ILogger logger, Exception exception);
}
