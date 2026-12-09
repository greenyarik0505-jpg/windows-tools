using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Island.Gestures;
using WindowsTools.Modules.Island.Media;
using WindowsTools.Modules.Island.Timers;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Optional top-screen Island overlay module displaying prioritized activities from other modules.
/// </summary>
public sealed partial class IslandModule : IModule, IModuleSettingsProvider, IAsyncDisposable
{
    internal const string ModuleId = "island";
    private const string _gestureSettingsKey = "island.gestures";

    private readonly IActivityHub _activityHub;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly ILogger<IslandOverlayWindow>? _logger;
    private readonly ISettingsStore? _settingsStore;
    private readonly ITrayHost? _trayHost;
    private readonly ILocalizationService? _localization;
    private readonly ITimerAlertPlayer? _injectedAlertPlayer;
    private readonly TimeProvider? _timeProvider;
    private readonly IMediaSessionSource? _injectedMediaSource;
    private readonly Lock _trayGate = new();

    private IslandViewModel? _viewModel;
    private IslandOverlayWindow? _overlayWindow;
    private IslandTimerService? _timerService;
    private WindowsTimerAlertPlayer? _ownedAlertPlayer;
    private TimerExpandedView? _timerExpandedView;
    private IDisposable? _traySectionRegistration;
    private IMediaSessionSource? _mediaSource;
    private bool _ownsMediaSource;
    private MediaActivityPublisher? _mediaPublisher;
    private MediaExpandedView? _mediaExpandedView;
    private IslandGestureEvaluator? _gestureEvaluator;
    private IslandGestureSettings _gestureSettings = new();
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
    [ActivatorUtilitiesConstructor]
    public IslandModule(
        IActivityHub activityHub,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ISettingsStore? settingsStore = null,
        ITrayHost? trayHost = null,
        ILocalizationService? localization = null,
        ITimerAlertPlayer? alertPlayer = null,
        TimeProvider? timeProvider = null)
        : this(
            activityHub,
            mediaSessionSource: null,
            dispatcherQueue,
            logger,
            settingsStore,
            trayHost,
            localization,
            alertPlayer,
            timeProvider)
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
    public IslandModule(
        IActivityHub activityHub,
        IMediaSessionSource? mediaSessionSource,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ISettingsStore? settingsStore = null,
        ITrayHost? trayHost = null,
        ILocalizationService? localization = null,
        ITimerAlertPlayer? alertPlayer = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _injectedMediaSource = mediaSessionSource;
        _dispatcherQueue = dispatcherQueue;
        _logger = logger;
        _settingsStore = settingsStore;
        _trayHost = trayHost;
        _localization = localization;
        _injectedAlertPlayer = alertPlayer;
        _timeProvider = timeProvider;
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
    public IslandTimerService? TimerService => _timerService;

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
        _viewModel ??= new IslandViewModel(_activityHub);
        await LoadGestureSettingsAsync(ct).ConfigureAwait(false);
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
                        HandleGestureActionAsync);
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

        await StopMediaMonitoringAsync(ct).ConfigureAwait(false);

        if (_overlayWindow is not null && _dispatcherQueue is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _overlayWindow?.Shutdown();
                    _overlayWindow = null;
                    _timerExpandedView = null;
                    _mediaExpandedView = null;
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
                _viewModel?.Dispose();
                _viewModel = null;
                tcs.TrySetResult();
            }

            await tcs.Task.ConfigureAwait(false);
            return;
        }

        _timerExpandedView = null;
        _mediaExpandedView = null;
        _gestureEvaluator = null;
        _viewModel?.Dispose();
        _viewModel = null;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    /// <inheritdoc />
    public object CreateSettingsContent()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = GetLocalized("Island_Gestures_Header", "Touchpad and scroll gestures"),
            FontWeight = FontWeights.SemiBold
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
        return panel;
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

        panel.Loaded += (_, _) =>
        {
            timerService.StateChanged += OnTimerChanged;
            RenderActiveTimers();
        };

        panel.Unloaded += (_, _) =>
        {
            timerService.StateChanged -= OnTimerChanged;
        };

        panel.Children.Add(presetRow);
        panel.Children.Add(customRow);
        panel.Children.Add(activeListPanel);
        panel.Children.Add(hintText);
        RenderActiveTimers();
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

        Func<MediaActivityPublisher, object>? expandedContentFactory = _dispatcherQueue is null
            ? null
            : publisher => _mediaExpandedView ??= new MediaExpandedView(publisher);

        _mediaPublisher = new MediaActivityPublisher(_activityHub, _mediaSource, expandedContentFactory);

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media session source failed to start.")]
    private static partial void LogMediaStartFailed(ILogger logger, Exception ex);
}
