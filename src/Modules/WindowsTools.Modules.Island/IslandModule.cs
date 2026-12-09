using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Island.Timers;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Optional top-screen Island overlay module displaying prioritized activities from other modules.
/// </summary>
public sealed class IslandModule : IModule, IAsyncDisposable
{
    internal const string ModuleId = "island";

    private readonly IActivityHub _activityHub;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly ILogger<IslandOverlayWindow>? _logger;
    private readonly ISettingsStore? _settingsStore;
    private readonly ITrayHost? _trayHost;
    private readonly ILocalizationService? _localization;
    private readonly ITimerAlertPlayer? _injectedAlertPlayer;
    private readonly TimeProvider? _timeProvider;
    private readonly Lock _trayGate = new();

    private IslandViewModel? _viewModel;
    private IslandOverlayWindow? _overlayWindow;
    private IslandTimerService? _timerService;
    private WindowsTimerAlertPlayer? _ownedAlertPlayer;
    private TimerExpandedView? _timerExpandedView;
    private IDisposable? _traySectionRegistration;
    private EventHandler? _languageChangedHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandModule"/> class.
    /// </summary>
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
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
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
                _timerService?.EvaluateAndPublish(suppressAlerts: true);
                if (_trayHost is not null && _timerService is not null)
                {
                    RegisterTimerTraySection(_trayHost, _timerService);
                }
            };
            _localization.LanguageChanged += _languageChangedHandler;
        }

        if (_dispatcherQueue is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _overlayWindow ??= new IslandOverlayWindow(_viewModel, _logger, _localization);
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

            try
            {
                await tcs.Task.ConfigureAwait(false);
            }
            catch
            {
                await StopAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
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

        if (_dispatcherQueue is not null && _overlayWindow is not null)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    _overlayWindow?.Shutdown();
                    _overlayWindow = null;
                    _timerExpandedView = null;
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
                _viewModel?.Dispose();
                _viewModel = null;
                tcs.TrySetResult();
            }

            await tcs.Task.ConfigureAwait(false);
            return;
        }

        _timerExpandedView = null;
        _viewModel?.Dispose();
        _viewModel = null;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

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
}
