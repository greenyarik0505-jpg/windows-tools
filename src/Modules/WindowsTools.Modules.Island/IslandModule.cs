using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Theming;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Island.Accessories;
using WindowsTools.Modules.Island.Calendar;
using WindowsTools.Modules.Island.Companion;
using WindowsTools.Modules.Island.Downloads;
using WindowsTools.Modules.Island.Gestures;
using WindowsTools.Modules.Island.Media;
using WindowsTools.Modules.Island.Notifications;
using WindowsTools.Modules.Island.Timers;
using WindowsTools.Modules.Island.Watch;
using WinRT.Interop;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Optional top-screen Island overlay module displaying prioritized activities from other modules.
/// </summary>
public sealed partial class IslandModule : IModule, IModuleSettingsProvider, IAsyncDisposable
{
    internal const string ModuleId = "island";
    private const string _downloadsSettingsKey = "island.downloads";
    private const string _gestureSettingsKey = "island.gestures";
    private const string _placementSettingsKey = "island.placement";
    private const string _animationSettingsKey = "island.animations";

    private readonly IActivityHub _activityHub;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly ILogger<IslandOverlayWindow>? _logger;
    private readonly ISettingsStore? _settingsStore;
    private readonly ITrayHost? _trayHost;
    private readonly ILocalizationService? _localization;
    private readonly IAppThemeProvider? _themeProvider;
    private readonly ITimerAlertPlayer? _injectedAlertPlayer;
    private readonly TimeProvider? _timeProvider;
    private readonly IMediaSessionSource? _injectedMediaSource;
    private readonly ISystemNotificationSource? _injectedNotificationSource;
    private readonly IHookService? _hookService;
    private readonly Lock _trayGate = new();

    private IslandViewModel? _viewModel;
    private IslandOverlayWindow? _overlayWindow;
    private IslandTimerService? _timerService;
    private IslandCompanionService? _companionService;
    private CompanionExpandedView? _companionExpandedView;
    private IslandNotificationService? _notificationService;
    private WindowsSystemNotificationSource? _ownedNotificationSource;
    private NotificationExpandedView? _notificationExpandedView;
    private IslandWatchService? _watchService;
    private WindowsTimerAlertPlayer? _ownedAlertPlayer;
    private TimerExpandedView? _timerExpandedView;
    private IDisposable? _traySectionRegistration;
    private IMediaSessionSource? _mediaSource;
    private bool _ownsMediaSource;
    private MediaActivityPublisher? _mediaPublisher;
    private MediaLyricsService? _lyricsService;
    private MediaExpandedView? _mediaExpandedView;
    private MusicBarsPreferences? _musicBarsPreferences;
    private CollapsedMusicBarsPresenter? _collapsedMusicBars;
    private AudioPeakMeter? _audioPeakMeter;
    private CalendarService? _calendarService;
    private CalendarExpandedView? _calendarExpandedView;
    private AccessoryMonitorService? _accessoryService;
    private AccessoryExpandedView? _accessoryExpandedView;
    private DownloadsWatcherService? _downloadsWatcher;
    private DownloadsExpandedView? _downloadsExpandedView;
    private DownloadMonitorSettings _downloadSettings = new();
    private IslandGestureEvaluator? _gestureEvaluator;
    private IslandGestureSettings _gestureSettings = new();
    private IslandPlacementSettings _placementSettings = new();
    private IslandAnimationSettings _animationSettings = new();
    private CancellationTokenSource? _mediaCts;
    private Task? _mediaStartTask;
    private EventHandler? _languageChangedHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandModule"/> class.
    /// </summary>
    /// <param name="activityHub">Shared activity hub.</param>
    /// <param name="dispatcherQueue">Optional UI dispatcher queue; pass <c>null</c> in headless unit tests.</param>
    /// <param name="logger">Optional logger for overlay diagnostics.</param>
    /// <param name="settingsStore">Optional settings store used to persist timer state.</param>
    /// <param name="trayHost">Optional tray host for the timers section.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    /// <param name="alertPlayer">Optional timer alert player; a Windows player is created when omitted and a UI dispatcher is available.</param>
    /// <param name="timeProvider">Optional time provider; defaults to the system clock.</param>
    /// <param name="hookService">Optional global hook service used for closing an open detail card via Esc.</param>
    /// <param name="themeProvider">Optional theme provider for live light/dark switching.</param>
    [ActivatorUtilitiesConstructor]
    public IslandModule(
        IActivityHub activityHub,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ISettingsStore? settingsStore = null,
        ITrayHost? trayHost = null,
        ILocalizationService? localization = null,
        ITimerAlertPlayer? alertPlayer = null,
        TimeProvider? timeProvider = null,
        IHookService? hookService = null,
        IAppThemeProvider? themeProvider = null)
        : this(
            activityHub,
            mediaSessionSource: null,
            dispatcherQueue,
            logger,
            settingsStore,
            trayHost,
            localization,
            alertPlayer,
            timeProvider,
            notificationSource: null,
            hookService,
            themeProvider)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandModule"/> class with an explicit media session source.
    /// </summary>
    /// <param name="activityHub">Shared activity hub.</param>
    /// <param name="mediaSessionSource">Media session source; when <c>null</c> a Windows source is created if a UI dispatcher is available.</param>
    /// <param name="dispatcherQueue">Optional UI dispatcher queue; pass <c>null</c> in headless unit tests.</param>
    /// <param name="logger">Optional logger for overlay diagnostics.</param>
    /// <param name="settingsStore">Optional settings store used to persist timer state.</param>
    /// <param name="trayHost">Optional tray host for the timers section.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    /// <param name="alertPlayer">Optional timer alert player; a Windows player is created when omitted and a UI dispatcher is available.</param>
    /// <param name="timeProvider">Optional time provider; defaults to the system clock.</param>
    /// <param name="notificationSource">Optional notification source; used by tests.</param>
    /// <param name="hookService">Optional global hook service used for closing an open detail card via Esc.</param>
    /// <param name="themeProvider">Optional theme provider for live light/dark switching.</param>
    public IslandModule(
        IActivityHub activityHub,
        IMediaSessionSource? mediaSessionSource,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ISettingsStore? settingsStore = null,
        ITrayHost? trayHost = null,
        ILocalizationService? localization = null,
        ITimerAlertPlayer? alertPlayer = null,
        TimeProvider? timeProvider = null,
        ISystemNotificationSource? notificationSource = null,
        IHookService? hookService = null,
        IAppThemeProvider? themeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _injectedMediaSource = mediaSessionSource;
        _injectedNotificationSource = notificationSource;
        _dispatcherQueue = dispatcherQueue;
        _logger = logger;
        _settingsStore = settingsStore;
        _trayHost = trayHost;
        _localization = localization;
        _injectedAlertPlayer = alertPlayer;
        _timeProvider = timeProvider;
        _hookService = hookService;
        _themeProvider = themeProvider;
    }

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        IslandStrings.Get("Module_Name", "Island"),
        IslandStrings.Get("Module_Description", "Top-screen activity overlay pill for active modules and AI agents."),
        IconGlyph: "\uE8A7",
        IsExperimental: false,
        RequiresAdmin: false,
        EnabledByDefault: true);

    /// <summary>
    /// Gets the active view model while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public IslandViewModel? CurrentViewModel => _viewModel;

    /// <summary>
    /// Gets the active timer/stopwatch/focus service while the module is running, or <c>null</c> when stopped.
    /// </summary>
    /// <summary>
    /// Gets the active timer/stopwatch/focus service while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public IslandTimerService? TimerService => _timerService;

    /// <summary>Gets the active window watch service while the module is running, or <c>null</c> when stopped.</summary>
    public IslandWatchService? WatchService => _watchService;
    /// <summary>
    /// Gets the active calendar reminder and month-grid service while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public CalendarService? CalendarService => _calendarService;

    /// <summary>
    /// Gets the active Bluetooth accessories monitor while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public AccessoryMonitorService? AccessoryService => _accessoryService;

    /// <summary>
    /// Gets the active downloads folder watcher while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public DownloadsWatcherService? DownloadsWatcher => _downloadsWatcher;

    /// <summary>
    /// Gets the active system notifications service while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public IslandNotificationService? NotificationService => _notificationService;

    /// <summary>
    /// Gets the active Companion mascot service while the module is running, or <c>null</c> when stopped.
    /// </summary>
    public IslandCompanionService? CompanionService => _companionService;

    /// <summary>Gets the active lyrics service while the module is running, or <c>null</c> when stopped.</summary>
    public MediaLyricsService? LyricsService => _lyricsService;

    /// <summary>Gets the currently loaded Island animation style preference.</summary>
    public IslandAnimationStyle CurrentAnimationStyle => _animationSettings.Style;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(this);
    }


    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        IslandStrings.Configure(_localization);
        _viewModel ??= new IslandViewModel(_activityHub, _timeProvider);
        await LoadAnimationSettingsAsync(ct).ConfigureAwait(false);
        await LoadGestureSettingsAsync(ct).ConfigureAwait(false);
        await LoadPlacementSettingsAsync(ct).ConfigureAwait(false);
        _gestureEvaluator = new IslandGestureEvaluator(_gestureSettings, _timeProvider);
        StartMediaMonitoring();

        try
        {
            if (_timerService is null)
            {
                ITimerAlertPlayer? alertPlayer = _injectedAlertPlayer;
                if (alertPlayer is null && _dispatcherQueue is not null)
                {
                    _ownedAlertPlayer = new WindowsTimerAlertPlayer();
                    alertPlayer = _ownedAlertPlayer;
                }

                Func<IslandTimerService, object>? expandedFactory = _dispatcherQueue is null
                    ? null
                    : service => _timerExpandedView ??= new TimerExpandedView(service);

                _timerService = new IslandTimerService(
                    _activityHub,
                    _settingsStore,
                    alertPlayer,
                    _timeProvider,
                    _localization,
                    expandedFactory);
            }

            await _timerService.StartAsync(ct).ConfigureAwait(false);
            await StartCalendarServiceAsync(ct).ConfigureAwait(false);
            await StartAccessoryMonitorAsync(ct).ConfigureAwait(false);
            await StartDownloadsWatcherAsync(ct).ConfigureAwait(false);

            ISystemNotificationSource? notifSource = _injectedNotificationSource;
            if (notifSource is null && _dispatcherQueue is not null)
            {
                _ownedNotificationSource = new WindowsSystemNotificationSource();
                notifSource = _ownedNotificationSource;
            }

            if (notifSource is not null && _notificationService is null)
            {
                Func<IslandNotificationService, object>? notifExpandedFactory = _dispatcherQueue is null
                    ? null
                    : svc => _notificationExpandedView ??= new NotificationExpandedView(svc);
                _notificationService = new IslandNotificationService(
                    _activityHub,
                    notifSource,
                    _settingsStore,
                    notifExpandedFactory,
                    _timeProvider);
                await _notificationService.StartAsync(ct).ConfigureAwait(false);
            }

            _watchService ??= new IslandWatchService(_activityHub, _timeProvider);

            if (_musicBarsPreferences is not null)
            {
                await _musicBarsPreferences.LoadAsync(ct).ConfigureAwait(false);
            }

            if (_companionService is null)
            {
                Func<IslandCompanionService, object>? companionExpandedFactory = _dispatcherQueue is null
                    ? null
                    : svc => _companionExpandedView ??= new CompanionExpandedView(svc);
                _companionService = new IslandCompanionService(
                    _activityHub,
                    _settingsStore,
                    expandedContentFactory: companionExpandedFactory,
                    timeProvider: _timeProvider);
            }

            await _companionService.StartAsync(ct).ConfigureAwait(false);

            if (_trayHost is not null)
            {
                RegisterTimerTraySection(_trayHost, _timerService);
            }

            if (_localization is not null && _languageChangedHandler is null)
            {
                _languageChangedHandler = (_, _) =>
                {
                    _mediaPublisher?.Refresh();
                    _timerService?.EvaluateAndPublish(suppressAlerts: true);
                    _companionService?.Evaluate();
                    _calendarService?.RefreshLocalization();
                    _calendarExpandedView?.Refresh();
                    _accessoryService?.RefreshLocalization();
                    _accessoryExpandedView?.Refresh();
                    _downloadsWatcher?.RefreshLocalization();
                    _downloadsExpandedView?.Refresh();
                    if (_trayHost is not null && _timerService is not null)
                    {
                        RegisterTimerTraySection(_trayHost, _timerService);
                    }
                };
                _localization.LanguageChanged += _languageChangedHandler;
            }
        }
        catch
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (_dispatcherQueue is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _overlayWindow ??= new IslandOverlayWindow(
                        _viewModel,
                        _logger,
                        _localization,
                        _gestureEvaluator,
                        HandleGestureActionAsync,
                        _placementSettings,
                        SavePlacementSettings,
                        _themeProvider,
                        _hookService);
                    if (_collapsedMusicBars is null && _mediaPublisher is not null && _musicBarsPreferences is not null)
                    {
                        _collapsedMusicBars = new CollapsedMusicBarsPresenter(
                            _viewModel,
                            _mediaPublisher,
                            _musicBarsPreferences,
                            _overlayWindow.CollapsedMusicBars,
                            CreateMusicBarsLevelSource());
                    }

                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }))
            {
                tcs.TrySetCanceled(ct);
            }

            await CleanupOnFailureAsync(tcs.Task).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (_localization is not null && _languageChangedHandler is not null)
        {
            _localization.LanguageChanged -= _languageChangedHandler;
            _languageChangedHandler = null;
        }

        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = null;
        }

        if (_timerService is not null)
        {
            await _timerService.StopAsync(ct).ConfigureAwait(false);
            await _timerService.DisposeAsync().ConfigureAwait(false);
            _timerService = null;
        }

        _ownedAlertPlayer?.Dispose();
        _ownedAlertPlayer = null;

        if (_calendarService is not null)
        {
            await _calendarService.StopAsync(ct).ConfigureAwait(false);
            await _calendarService.DisposeAsync().ConfigureAwait(false);
            _calendarService = null;
        }

        if (_accessoryService is not null)
        {
            await _accessoryService.StopAsync(ct).ConfigureAwait(false);
            await _accessoryService.DisposeAsync().ConfigureAwait(false);
            _accessoryService = null;
        }

        _downloadsWatcher?.Dispose();
        _downloadsWatcher = null;

        await StopMediaMonitoringAsync(ct).ConfigureAwait(false);

        if (_notificationService is not null)
        {
            await _notificationService.StopAsync(ct).ConfigureAwait(false);
            await _notificationService.DisposeAsync().ConfigureAwait(false);
            _notificationService = null;
        }

        if (_ownedNotificationSource is not null)
        {
            await _ownedNotificationSource.DisposeAsync().ConfigureAwait(false);
            _ownedNotificationSource = null;
        }

        _notificationExpandedView = null;

        if (_companionService is not null)
        {
            await _companionService.StopAsync(ct).ConfigureAwait(false);
            await _companionService.DisposeAsync().ConfigureAwait(false);
            _companionService = null;
        }

        _companionExpandedView = null;

        if (_watchService is not null)
        {
            await _watchService.DisposeAsync().ConfigureAwait(false);
            _watchService = null;
        }

        if (_overlayWindow is not null && _dispatcherQueue is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _collapsedMusicBars?.Dispose();
                    _collapsedMusicBars = null;
                    _overlayWindow?.Shutdown();
                    _overlayWindow = null;
                    _timerExpandedView = null;
                    _mediaExpandedView = null;
                    _calendarExpandedView = null;
                    _accessoryExpandedView = null;
                    _downloadsExpandedView = null;
                    _viewModel?.Dispose();
                    _viewModel = null;
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }))
            {
                _timerExpandedView = null;
                _mediaExpandedView = null;
                _calendarExpandedView = null;
                _accessoryExpandedView = null;
                _downloadsExpandedView = null;
                _viewModel?.Dispose();
                _viewModel = null;
                tcs.TrySetResult();
            }

            await tcs.Task.ConfigureAwait(false);
            return;
        }

        _timerExpandedView = null;
        _mediaExpandedView = null;
        _calendarExpandedView = null;
        _accessoryExpandedView = null;
        _downloadsExpandedView = null;
        _gestureEvaluator = null;
        _viewModel?.Dispose();
        _viewModel = null;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    /// <inheritdoc />
    public object CreateSettingsContent()
    {
        // Each Island feature contributes its own section; they stack on a single settings page.
        var root = new StackPanel { Spacing = 24 };
        root.Children.Add(CreateAnimationsSettingsSection());
        root.Children.Add(CreateDownloadsSettingsSection());
        root.Children.Add(CreateGestureSettingsSection());
        root.Children.Add(new NotificationSettingsPanel(_notificationService));
        root.Children.Add(CreateCompanionSettingsSection());
        root.Children.Add(CreateLyricsSettingsSection());
        return root;
    }

    private StackPanel CreateAnimationsSettingsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        var items = new[]
        {
            new ComboBoxItem { Content = GetLocalized("Island_Animations_Off", "Off"), Tag = IslandAnimationStyle.Off },
            new ComboBoxItem { Content = GetLocalized("Island_Animations_Gentle", "Gentle (Fluent)"), Tag = IslandAnimationStyle.Gentle },
            new ComboBoxItem { Content = GetLocalized("Island_Animations_Dynamic", "Dynamic (Spring & Glow)"), Tag = IslandAnimationStyle.Dynamic }
        };

        var combo = new ComboBox
        {
            Header = GetLocalized("Island_Animations_Header", "Island animations"),
            MinWidth = 240,
            SelectedIndex = Array.FindIndex(items, i => i.Tag is IslandAnimationStyle style && style == _animationSettings.Style)
        };
        foreach (var item in items)
        {
            combo.Items.Add(item);
        }

        if (combo.SelectedIndex < 0)
        {
            combo.SelectedIndex = 2;
        }

        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem { Tag: IslandAnimationStyle selected })
            {
                return;
            }

            var next = new IslandAnimationSettings { SchemaVersion = 1, Style = selected };
            _animationSettings = next;
            IslandAnimations.Style = selected;
            _overlayWindow?.RefreshAnimationStyle();

            try
            {
                if (_settingsStore is not null)
                {
                    await _settingsStore.SaveAsync(_animationSettingsKey, next);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_logger is not null)
                {
                    LogMediaStartFailed(_logger, ex);
                }
            }
        };

        panel.Children.Add(combo);
        return panel;
    }

    private StackPanel CreateLyricsSettingsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        var toggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Lyrics_Toggle", "Show synced lyrics (lrclib.net)"),
            IsOn = _lyricsService?.IsEnabled ?? false,
            IsEnabled = _lyricsService is not null
        };
        toggle.Toggled += async (_, _) => { if (_lyricsService is not null) { await _lyricsService.SetEnabledAsync(toggle.IsOn); } };
        panel.Children.Add(toggle);
        return panel;
    }

    private StackPanel CreateCompanionSettingsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        var toggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Companion_Toggle", "Island Companion mascot"),
            IsOn = _companionService?.IsEnabled ?? false,
            IsEnabled = _companionService is not null
        };
        toggle.Toggled += async (_, _) =>
        {
            if (_companionService is not null)
            {
                await _companionService.SetEnabledAsync(toggle.IsOn);
            }
        };
        panel.Children.Add(toggle);
        return panel;
    }

    private StackPanel CreateGestureSettingsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = GetLocalized("Island_Gestures_Header", "Touchpad and scroll gestures"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var scrollToggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Gestures_ScrollLabel", "Scroll wheel over Island to open or collapse"),
            IsOn = _gestureSettings.ScrollToToggleEnabled
        };
        var swipeToggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Gestures_SwipeLabel", "Swipe horizontally over Island to switch media tracks"),
            IsOn = _gestureSettings.SwipeTracksEnabled
        };

        async Task SaveGesturesAsync()
        {
            var next = new IslandGestureSettings
            {
                SchemaVersion = 1,
                ScrollToToggleEnabled = scrollToggle.IsOn,
                SwipeTracksEnabled = swipeToggle.IsOn
            };
            _gestureSettings = next;
            if (_gestureEvaluator is not null)
            {
                _gestureEvaluator.Settings = next;
            }

            try
            {
                if (_settingsStore is not null)
                {
                    await _settingsStore.SaveAsync(_gestureSettingsKey, next);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_logger is not null)
                {
                    LogMediaStartFailed(_logger, ex);
                }
            }
        }

        scrollToggle.Toggled += async (_, _) => await SaveGesturesAsync();
        swipeToggle.Toggled += async (_, _) => await SaveGesturesAsync();

        panel.Children.Add(scrollToggle);
        panel.Children.Add(swipeToggle);
        panel.Children.Add(new TextBlock
        {
            Text = GetLocalized("Island_Placement_DragHint", "Drag Island anywhere on screen; double-click to reset to top-center."),
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        var resetPlacementButton = new Button
        {
            Content = GetLocalized("Island_Placement_ResetButton", "Reset position to top-center"),
            IsEnabled = _overlayWindow is not null,
        };
        resetPlacementButton.Click += (_, _) => _overlayWindow?.ResetPlacement();
        panel.Children.Add(resetPlacementButton);
        return panel;
    }

    private async Task LoadPlacementSettingsAsync(CancellationToken ct)
    {
        if (_settingsStore is null)
        {
            return;
        }

        try
        {
            _placementSettings = await _settingsStore
                .LoadAsync(_placementSettingsKey, new IslandPlacementSettings(), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _placementSettings = new IslandPlacementSettings();
        }
    }

    private void SavePlacementSettings(IslandPlacementSettings settings)
    {
        _placementSettings = settings;
        if (_settingsStore is null)
        {
            return;
        }

        _ = SavePlacementAsync(settings);
    }

    private async Task SavePlacementAsync(IslandPlacementSettings settings)
    {
        try
        {
            if (_settingsStore is not null)
            {
                await _settingsStore.SaveAsync(_placementSettingsKey, settings).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_logger is not null)
            {
                LogMediaStartFailed(_logger, ex);
            }
        }
    }

    private async Task LoadAnimationSettingsAsync(CancellationToken ct)
    {
        if (_settingsStore is not null)
        {
            try
            {
                _animationSettings = await _settingsStore
                    .LoadAsync(_animationSettingsKey, new IslandAnimationSettings(), ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _animationSettings = new IslandAnimationSettings();
            }
        }

        IslandAnimations.Style = _animationSettings.Style;
    }

    private async Task LoadGestureSettingsAsync(CancellationToken ct)
    {
        if (_settingsStore is null)
        {
            return;
        }

        try
        {
            _gestureSettings = await _settingsStore
                .LoadAsync(_gestureSettingsKey, new IslandGestureSettings(), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _gestureSettings = new IslandGestureSettings();
        }
    }

    private Task HandleGestureActionAsync(IslandGestureAction action) => action switch
    {
        IslandGestureAction.NextTrack when _mediaPublisher is not null => _mediaPublisher.NextAsync(),
        IslandGestureAction.PreviousTrack when _mediaPublisher is not null => _mediaPublisher.PreviousAsync(),
        _ => Task.CompletedTask
    };

    private StackPanel CreateDownloadsSettingsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = GetLocalized("Island_Downloads_SettingsHeader", "Downloads folder monitor"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var toggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Downloads_EnableLabel", "Watch folder for new downloads"),
            IsOn = _downloadSettings.IsEnabled
        };

        var folderText = new TextBlock
        {
            Text = DownloadFileClassifier.ResolveWatchFolder(_downloadSettings.WatchFolderPath),
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };
        var missingHint = new TextBlock
        {
            Text = GetLocalized("Island_Downloads_FolderMissing", "Selected folder does not exist."),
            Opacity = 0.75,
            Visibility = Directory.Exists(folderText.Text) ? Visibility.Collapsed : Visibility.Visible
        };

        async Task PersistDownloadsSettingsAsync()
        {
            try
            {
                if (_settingsStore is not null)
                {
                    await _settingsStore.SaveAsync(_downloadsSettingsKey, _downloadSettings);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep live watcher active even if disk persistence fails.
            }

            ApplyDownloadWatcherSettings();
            var resolved = DownloadFileClassifier.ResolveWatchFolder(_downloadSettings.WatchFolderPath);
            folderText.Text = resolved;
            missingHint.Visibility = Directory.Exists(resolved) ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task RunSettingsActionAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                if (_logger is not null) { LogMediaStartFailed(_logger, ex); }
            }
        }

        toggle.Toggled += async (_, _) => await RunSettingsActionAsync(async () =>
        {
            _downloadSettings.IsEnabled = toggle.IsOn;
            await PersistDownloadsSettingsAsync();
        });

        var browseBtn = new Button { Content = GetLocalized("Island_Downloads_BrowseFolder", "Choose folder...") };
        browseBtn.Click += async (_, _) => await RunSettingsActionAsync(async () =>
        {
            if (panel.XamlRoot?.ContentIslandEnvironment?.AppWindowId is not { Value: not 0 } appWindowId) { return; }
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(appWindowId));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || string.IsNullOrWhiteSpace(folder.Path)) { return; }
            _downloadSettings.WatchFolderPath = folder.Path;
            await PersistDownloadsSettingsAsync();
        });

        var resetBtn = new Button { Content = GetLocalized("Island_Downloads_ResetFolder", "Default (Downloads)") };
        resetBtn.Click += async (_, _) => await RunSettingsActionAsync(async () =>
        {
            _downloadSettings.WatchFolderPath = null;
            await PersistDownloadsSettingsAsync();
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(browseBtn);
        actions.Children.Add(resetBtn);
        panel.Children.Add(toggle);
        panel.Children.Add(folderText);
        panel.Children.Add(missingHint);
        panel.Children.Add(actions);
        return panel;
    }

    private async Task StartDownloadsWatcherAsync(CancellationToken ct)
    {
        if (_settingsStore is not null)
        {
            try
            {
                _downloadSettings = await _settingsStore
                    .LoadAsync(_downloadsSettingsKey, new DownloadMonitorSettings(), ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _downloadSettings = new DownloadMonitorSettings();
            }
        }

        if (_downloadsWatcher is null)
        {
            Func<DownloadsWatcherService, object>? expandedFactory = _dispatcherQueue is null
                ? null
                : service => _downloadsExpandedView ??= new DownloadsExpandedView(service);
            _downloadsWatcher = new DownloadsWatcherService(_activityHub, expandedFactory, _timeProvider);
        }

        ApplyDownloadWatcherSettings();
    }

    private void ApplyDownloadWatcherSettings()
    {
        if (_downloadsWatcher is null)
        {
            return;
        }

        if (_downloadSettings.IsEnabled)
        {
            _downloadsWatcher.StartWatching(DownloadFileClassifier.ResolveWatchFolder(_downloadSettings.WatchFolderPath));
        }
        else
        {
            _downloadsWatcher.StopWatching();
        }
    }

    private void RegisterTimerTraySection(ITrayHost trayHost, IslandTimerService timerService)
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                GetLocalized("Island_Timer_TraySectionTitle", "Timers & Focus"),
                Order: 15,
                () => BuildTrayTimerContent(timerService)));
        }
    }

    private StackPanel BuildTrayTimerContent(IslandTimerService timerService)
    {
        var panel = new StackPanel { Spacing = 8 };

        async Task SafeExecuteAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        var presetRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        Button CreatePresetButton(string label, TimeSpan duration)
        {
            var btn = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4) };
            btn.Click += async (_, _) => await SafeExecuteAsync(() => timerService.StartCountdownAsync(duration));
            return btn;
        }

        presetRow.Children.Add(CreatePresetButton(GetLocalized("Island_Timer_Preset5m", "5m"), TimeSpan.FromMinutes(5)));
        presetRow.Children.Add(CreatePresetButton(GetLocalized("Island_Timer_Preset15m", "15m"), TimeSpan.FromMinutes(15)));
        presetRow.Children.Add(CreatePresetButton(GetLocalized("Island_Timer_Preset25m", "25m"), TimeSpan.FromMinutes(25)));

        var focusBtn = new Button
        {
            Content = GetLocalized("Island_Timer_StartFocus", "Focus"),
            Padding = new Thickness(8, 4, 8, 4)
        };
        focusBtn.Click += async (_, _) => await SafeExecuteAsync(() => timerService.StartFocusSessionAsync());
        presetRow.Children.Add(focusBtn);

        var stopwatchBtn = new Button
        {
            Content = GetLocalized("Island_Timer_StopwatchLabel", "Stopwatch"),
            Padding = new Thickness(8, 4, 8, 4)
        };
        stopwatchBtn.Click += async (_, _) => await SafeExecuteAsync(() => timerService.StartOrToggleStopwatchAsync());
        presetRow.Children.Add(stopwatchBtn);

        if (_calendarService is { } calService)
        {
            var calBtn = new Button
            {
                Content = GetLocalized("Island_Calendar_Title", "Calendar"),
                Padding = new Thickness(8, 4, 8, 4)
            };
            calBtn.Click += (_, _) => calService.TogglePinned();
            presetRow.Children.Add(calBtn);
        }

        var customMinutesBox = new NumberBox
        {
            Value = 10,
            Minimum = 1,
            Maximum = 240,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 120
        };
        var startCustomBtn = new Button
        {
            Content = GetLocalized("Island_Timer_StartCustom", "Start timer"),
            Padding = new Thickness(10, 4, 10, 4)
        };
        startCustomBtn.Click += async (_, _) =>
        {
            var mins = double.IsNaN(customMinutesBox.Value) ? 10 : Math.Clamp(customMinutesBox.Value, 1, 240);
            await SafeExecuteAsync(() => timerService.StartCountdownAsync(TimeSpan.FromMinutes(mins)));
        };

        var customRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        customRow.Children.Add(customMinutesBox);
        customRow.Children.Add(startCustomBtn);

        var activeListPanel = new StackPanel { Spacing = 4 };
        var hintText = new TextBlock
        {
            Text = GetLocalized("Island_Timer_HotkeyHint", "Click an active item to pause, resume, or dismiss."),
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        };

        void RenderActiveTimers()
        {
            activeListPanel.Children.Clear();
            var snapshots = timerService.GetSnapshots();
            foreach (var snap in snapshots)
            {
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var timeText = IslandTimerService.FormatDuration(
                    snap.DisplayDuration,
                    roundUp: snap.Mode != ClockMode.Stopwatch);
                var labelText = new TextBlock
                {
                    Text = string.Create(CultureInfo.CurrentCulture, $"{snap.Label} · {timeText}"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(labelText, 0);
                row.Children.Add(labelText);

                if (snap.State != ClockSessionState.Completed)
                {
                    var toggleBtn = new Button
                    {
                        Padding = new Thickness(6, 2, 6, 2),
                        Content = new FontIcon
                        {
                            Glyph = snap.State == ClockSessionState.Running ? "\uE769" : "\uE768",
                            FontSize = 11
                        }
                    };
                    var id = snap.Id;
                    var isRunning = snap.State == ClockSessionState.Running;
                    toggleBtn.Click += async (_, _) =>
                    {
                        await SafeExecuteAsync(() => isRunning
                            ? timerService.PauseAsync(id)
                            : timerService.ResumeAsync(id));
                    };
                    Grid.SetColumn(toggleBtn, 1);
                    row.Children.Add(toggleBtn);
                }

                var removeBtn = new Button
                {
                    Padding = new Thickness(6, 2, 6, 2),
                    Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }
                };
                var removeId = snap.Id;
                removeBtn.Click += async (_, _) => await SafeExecuteAsync(() => timerService.RemoveAsync(removeId));
                Grid.SetColumn(removeBtn, 2);
                row.Children.Add(removeBtn);

                activeListPanel.Children.Add(row);
            }
        }

        void OnTimerChanged(object? sender, EventArgs e)
        {
            panel.DispatcherQueue?.TryEnqueue(RenderActiveTimers);
        }

        var accessoriesStatusText = new TextBlock { Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        void RenderAccessoriesStatus()
        {
            var devices = _accessoryService?.GetConnectedDevices() ?? [];
            if (devices.Count == 0)
            {
                accessoriesStatusText.Text = GetLocalized("Island_Accessory_NoneConnected", "Accessories: none connected");
                return;
            }

            var items = devices.Select(d => d.BatteryPercent is int pct ? $"{d.Name} ({pct}%)" : d.Name);
            accessoriesStatusText.Text = string.Concat(GetLocalized("Island_Accessory_TrayPrefix", "Accessories: "), string.Join(", ", items));
        }

        void OnAccessoryChanged(object? sender, EventArgs e) => panel.DispatcherQueue?.TryEnqueue(RenderAccessoriesStatus);

        panel.Loaded += (_, _) =>
        {
            timerService.StateChanged += OnTimerChanged;
            if (_accessoryService is not null) { _accessoryService.StateChanged += OnAccessoryChanged; }
            RenderActiveTimers();
            RenderAccessoriesStatus();
        };

        panel.Unloaded += (_, _) =>
        {
            timerService.StateChanged -= OnTimerChanged;
            if (_accessoryService is not null) { _accessoryService.StateChanged -= OnAccessoryChanged; }
        };

        var watchWinBox = new ComboBox { PlaceholderText = GetLocalized("Island_Watch_PickWindow", "Select window"), MinWidth = 140 };
        var watchModeBox = new ComboBox
        {
            ItemsSource = new[]
            {
                GetLocalized("Island_Watch_ModeChange", "Any change"),
                GetLocalized("Island_Watch_ModeSettled", "Stopped changing"),
                GetLocalized("Island_Watch_ModeText", "Text appears")
            },
            SelectedIndex = 0
        };
        var watchTextBox = new TextBox { PlaceholderText = GetLocalized("Island_Watch_TargetText", "Text to match..."), Visibility = Visibility.Collapsed };
        watchModeBox.SelectionChanged += (_, _) => watchTextBox.Visibility = watchModeBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

        var watchToggle = new Button
        {
            Content = GetLocalized("Island_Watch_StartFirst", "Watch window"),
            Padding = new Thickness(8, 4, 8, 4)
        };
        watchToggle.Click += async (_, _) =>
        {
            if (_watchService is null) { return; }
            if (_watchService.IsWatching)
            {
                _watchService.StopWatch();
                watchToggle.Content = GetLocalized("Island_Watch_StartFirst", "Watch window");
                return;
            }

            if (watchWinBox.SelectedItem is WatchCandidateWindow picked)
            {
                var mode = (WatchTriggerMode)Math.Clamp(watchModeBox.SelectedIndex, 0, 2);
                if (await _watchService.StartWatchAsync(new WatchConfig(picked.Hwnd, picked.Title, mode, watchTextBox.Text, WatchRegion.Full, TimeSpan.FromSeconds(5))))
                {
                    watchToggle.Content = GetLocalized("Island_Watch_Stop", "Stop watch");
                }
            }
        };

        var watchRow = new StackPanel { Spacing = 4, Children = { watchWinBox, watchModeBox, watchTextBox, watchToggle } };
        panel.Loaded += (_, _) =>
        {
            watchWinBox.ItemsSource = IslandWatchService.ListCandidateWindows();
            watchWinBox.DisplayMemberPath = nameof(WatchCandidateWindow.Title);
            if (watchWinBox.SelectedIndex < 0 && watchWinBox.Items.Count > 0) { watchWinBox.SelectedIndex = 0; }
        };

        var companionToggle = new ToggleSwitch
        {
            Header = GetLocalized("Island_Companion_Toggle", "Island Companion mascot"),
            IsOn = _companionService?.IsEnabled ?? false
        };
        companionToggle.Toggled += async (_, _) =>
        {
            if (_companionService is not null)
            {
                await _companionService.SetEnabledAsync(companionToggle.IsOn);
            }
        };

        panel.Children.Add(presetRow);
        panel.Children.Add(customRow);
        panel.Children.Add(activeListPanel);
        panel.Children.Add(companionToggle);
        panel.Children.Add(watchRow);
        panel.Children.Add(hintText);
        panel.Children.Add(accessoriesStatusText);
        RenderActiveTimers();
        RenderAccessoriesStatus();
        return panel;
    }

    private string GetLocalized(string key, string fallback)
    {
        if (_localization is not null)
        {
            var value = _localization.GetString(ModuleId, key);
            if (!string.IsNullOrEmpty(value) && !string.Equals(value, key, StringComparison.Ordinal))
            {
                return value;
            }
        }

        return IslandStrings.Get(key, fallback);
    }

    private async Task CleanupOnFailureAsync(Task uiStartTask)
    {
        try
        {
            await uiStartTask.ConfigureAwait(false);
        }
        catch
        {
            // Overlay creation failed: tear down timers, tray, media and the view model so a retry starts clean.
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task StartCalendarServiceAsync(CancellationToken ct)
    {
        if (_calendarService is null)
        {
            Func<CalendarService, object>? expandedFactory = _dispatcherQueue is null
                ? null
                : service => _calendarExpandedView ??= new CalendarExpandedView(service);
            _calendarService = new CalendarService(
                _activityHub,
                new WindowsCalendarSource(),
                expandedFactory,
                _timeProvider);
        }

        await _calendarService.StartAsync(ct).ConfigureAwait(false);
    }

    private async Task StartAccessoryMonitorAsync(CancellationToken ct)
    {
        if (_accessoryService is null)
        {
            Func<AccessoryMonitorService, object>? expandedFactory = _dispatcherQueue is null
                ? null
                : service => _accessoryExpandedView ??= new AccessoryExpandedView(service);
            _accessoryService = new AccessoryMonitorService(
                _activityHub,
                new WindowsBluetoothAccessorySource(),
                expandedFactory,
                _timeProvider);
        }

        await _accessoryService.StartAsync(ct).ConfigureAwait(false);
    }

    private void StartMediaMonitoring()
    {
        if (_mediaPublisher is not null)
        {
            return;
        }

        if (_injectedMediaSource is not null)
        {
            _mediaSource = _injectedMediaSource;
            _ownsMediaSource = false;
        }
        else if (_dispatcherQueue is not null)
        {
            _mediaSource = new WindowsMediaSessionSource(_logger);
            _ownsMediaSource = true;
        }
        else
        {
            return;
        }

        _musicBarsPreferences = new MusicBarsPreferences(_settingsStore);
        var barsPreferences = _musicBarsPreferences;

        // Creating the meter is free; it opens the audio endpoint only when the bars first poll it while media plays.
        _audioPeakMeter = _dispatcherQueue is null ? null : new AudioPeakMeter();
        Func<MediaActivityPublisher, object>? expandedContentFactory = _dispatcherQueue is null
            ? null
            : publisher => _mediaExpandedView ??= new MediaExpandedView(
                publisher,
                barsPreferences,
                CreateMusicBarsLevelSource(),
                _lyricsService);

        _lyricsService ??= new MediaLyricsService(settingsStore: _settingsStore);
        _mediaPublisher = new MediaActivityPublisher(_activityHub, _mediaSource, expandedContentFactory);
        _ = _lyricsService.StartAsync(_mediaPublisher, CancellationToken.None);

        _mediaCts = new CancellationTokenSource();
        _mediaStartTask = StartMediaSourceAsync(_mediaSource, _mediaCts.Token);
    }

    private async Task StartMediaSourceAsync(IMediaSessionSource source, CancellationToken ct)
    {
        try
        {
            await source.StartAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogMediaStartFailed(_logger, ex);
            }
        }
    }

    private async Task StopMediaMonitoringAsync(CancellationToken ct)
    {
        _mediaCts?.Cancel();

        if (_mediaStartTask is not null)
        {
            try
            {
                await _mediaStartTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            _mediaStartTask = null;
        }

        _mediaCts?.Dispose();
        _mediaCts = null;

        _mediaPublisher?.Dispose();
        _mediaPublisher = null;

        // Bars still polling until the UI tear-down below fall back to the decorative pattern once the meter is gone.
        _audioPeakMeter?.Dispose();
        _audioPeakMeter = null;
        if (_lyricsService is not null)
        {
            await _lyricsService.DisposeAsync().ConfigureAwait(false);
            _lyricsService = null;
        }

        if (_mediaSource is not null)
        {
            try
            {
                await _mediaSource.StopAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            if (_ownsMediaSource)
            {
                await _mediaSource.DisposeAsync().ConfigureAwait(false);
            }

            _mediaSource = null;
            _ownsMediaSource = false;
        }
    }

    private PeakMeterAudioLevelSource? CreateMusicBarsLevelSource()
    {
        // Each view gets its own source so the pill and the card keep separate envelopes; they share the one meter.
        var meter = _audioPeakMeter;
        return meter is null ? null : new PeakMeterAudioLevelSource(new AudioPeakMeterLevelMeter(meter), _logger);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media session source failed to start.")]
    private static partial void LogMediaStartFailed(ILogger logger, Exception ex);
}
