using WindowsTools.Core.Activities;
using WindowsTools.Core.Settings;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Island.Companion;

/// <summary>Coordinates the optional Island Companion mascot, fullscreen suppression, and activity-hub reactions.</summary>
public sealed class IslandCompanionService : IAsyncDisposable
{
    /// <summary>Activity identifier published to <see cref="IActivityHub"/>.</summary>
    public const string ActivityId = "island.companion";
    internal const string SettingsSectionId = "island.companion";

    private static readonly TimeSpan _greetingWindow = TimeSpan.FromSeconds(8);

    private readonly IActivityHub _activityHub;
    private readonly ISettingsStore? _settingsStore;
    private readonly Func<bool> _isFullscreen;
    private readonly Func<IslandCompanionService, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;

    private CompanionSettings _settings = new();
    private CancellationTokenSource? _lifecycleCts;
    private CancellationTokenSource? _greetingCts;
    private CompanionSnapshot _snapshot = new(false, false, CompanionMood.Idle, "Island_Companion_Idle", "Quietly watching");
    private bool _greetingActive;
    private bool _started;
    private bool _isUpdatingHub;

    /// <summary>Initializes a new instance of the <see cref="IslandCompanionService"/> class.</summary>
    public IslandCompanionService(
        IActivityHub activityHub,
        ISettingsStore? settingsStore = null,
        Func<bool>? isFullscreen = null,
        Func<IslandCompanionService, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _settingsStore = settingsStore;
        _isFullscreen = isFullscreen ?? (() => OverlayWindowInterop.IsFullscreenApplicationActive(0));
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Raised when Companion mood or enabled state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets whether Companion is currently enabled.</summary>
    public bool IsEnabled => _settings.Enabled;

    /// <summary>Gets the latest evaluated Companion state snapshot.</summary>
    public CompanionSnapshot Snapshot => _snapshot;

    /// <summary>Loads persisted toggle settings and begins reacting to activity hub events.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _lifecycleCts = new CancellationTokenSource();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new CompanionSettings(), ct).ConfigureAwait(false);
        }

        _activityHub.ActivitiesChanged += OnActivitiesChanged;
        _started = true;
        if (_settings.Enabled)
        {
            StartGreetingWindow();
        }

        Evaluate();
    }

    /// <summary>Detaches handlers, cancels timers, and removes Companion from the activity hub.</summary>
    public async Task StopAsync(CancellationToken ct)
    {
        _started = false;
        CancelGreeting();
        if (Interlocked.Exchange(ref _lifecycleCts, null) is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }

        _activityHub.ActivitiesChanged -= OnActivitiesChanged;
        _activityHub.Remove(ActivityId);
        _greetingActive = false;
        Evaluate();
    }

    /// <summary>Enables or disables Companion with a single switch and persists the choice.</summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        _settings = new CompanionSettings { Enabled = enabled };
        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        if (_started && enabled)
        {
            StartGreetingWindow();
        }
        else
        {
            CancelGreeting();
            _greetingActive = false;
        }

        Evaluate();
    }

    /// <summary>Triggers a brief greeting wave when Companion is enabled and not in fullscreen.</summary>
    public void WaveGreeting()
    {
        if (!_settings.Enabled)
        {
            return;
        }

        StartGreetingWindow();
        Evaluate();
    }

    /// <summary>Re-evaluates Companion mood against current system activities and fullscreen status.</summary>
    public void Evaluate()
    {
        var fullscreen = _isFullscreen();
        var external = _activityHub.Activities
            .Where(a => !(a.ModuleId == IslandModule.ModuleId && a.Id == ActivityId))
            .ToList();

        _snapshot = CompanionEvaluator.Evaluate(_settings.Enabled, fullscreen, _greetingActive, external);

        _isUpdatingHub = true;
        try
        {
            if (!_started || !_settings.Enabled || fullscreen)
            {
                _activityHub.Remove(ActivityId);
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            var moodLabel = IslandStrings.Get(_snapshot.HeadlineKey, _snapshot.DefaultHeadline);
            var title = IslandStrings.Get("Island_Companion_Name", "Bit");
            var glyph = _snapshot.Mood switch
            {
                CompanionMood.Celebrating => "\uE734",
                CompanionMood.Concerned => "\uE783",
                CompanionMood.Curious => "\uE897",
                CompanionMood.Greeting => "\uED1E",
                _ => "\uE899"
            };

            _activityHub.Update(new ActivityDescriptor(
                Id: ActivityId,
                ModuleId: IslandModule.ModuleId,
                Title: title,
                Subtitle: moodLabel,
                IconGlyph: glyph,
                Priority: ActivityPriority.Low,
                State: ActivityState.Active,
                CreateExpandedContent: _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
                OnPrimaryAction: WaveGreeting));
        }
        finally
        {
            _isUpdatingHub = false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops Companion and frees its resources.</summary>
    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    private void OnActivitiesChanged(object? sender, EventArgs e)
    {
        if (_started && !_isUpdatingHub)
        {
            Evaluate();
        }
    }

    private void StartGreetingWindow()
    {
        CancelGreeting();
        _greetingActive = true;
        if (_lifecycleCts is null || _lifecycleCts.IsCancellationRequested)
        {
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token);
        _greetingCts = cts;
        _ = EndGreetingAfterDelayAsync(cts.Token);
    }

    private void CancelGreeting()
    {
        if (Interlocked.Exchange(ref _greetingCts, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task EndGreetingAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(_greetingWindow, _timeProvider, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
            {
                _greetingActive = false;
                Evaluate();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when Companion restarts, waves again, or stops.
        }
    }
}
