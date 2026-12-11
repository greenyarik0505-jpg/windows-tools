using WindowsTools.Core.Activities;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Notifications;

/// <summary>Tracks Windows toast notifications, enforces app/DND filters, and publishes active banners to Island.</summary>
public sealed class IslandNotificationService : IAsyncDisposable
{
    /// <summary>Activity hub identifier published by this service.</summary>
    public const string ActivityId = "island.notifications";
    internal const string SettingsSectionId = "island.notifications";

    private static readonly TimeSpan _bannerDuration = TimeSpan.FromSeconds(12);
    private readonly IActivityHub _activityHub;
    private readonly ISystemNotificationSource _source;
    private readonly ISettingsStore? _settingsStore;
    private readonly Func<IslandNotificationService, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<uint> _seenIds = [];

    private IslandNotificationSettings _settings = new();
    private CancellationTokenSource? _lifecycleCts;
    private CancellationTokenSource? _autoHideCts;
    private NotificationAccessState _accessState = NotificationAccessState.Unspecified;
    private SystemNotificationItem? _currentNotification;
    private bool _baselineCaptured;
    private bool _permissionPromptDismissed;
    private bool _started;

    /// <summary>Initializes a new instance of the <see cref="IslandNotificationService"/> class.</summary>
    public IslandNotificationService(
        IActivityHub activityHub,
        ISystemNotificationSource source,
        ISettingsStore? settingsStore = null,
        Func<IslandNotificationService, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        ArgumentNullException.ThrowIfNull(source);
        _activityHub = activityHub;
        _source = source;
        _settingsStore = settingsStore;
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Raised whenever notification state, permissions, or settings change.</summary>
    public event EventHandler? StateChanged;
    /// <summary>Gets current Windows notification listener access status.</summary>
    public NotificationAccessState AccessState => _accessState;
    /// <summary>Gets current persisted settings snapshot.</summary>
    public IslandNotificationSettings Settings => _settings;
    /// <summary>Gets the active displayed notification, if any.</summary>
    public SystemNotificationItem? CurrentNotification => _currentNotification;

    /// <summary>Starts listening for system notifications and loads saved filter settings.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _lifecycleCts = new CancellationTokenSource();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new IslandNotificationSettings(), ct).ConfigureAwait(false);
        }

        _source.Changed += OnSourceChanged;
        await _source.StartAsync(ct).ConfigureAwait(false);
        _started = true;
        await RefreshAsync(isInitialBaseline: true, ct).ConfigureAwait(false);
    }

    /// <summary>Stops listening, cancels timers, and removes any published notification activity.</summary>
    public async Task StopAsync(CancellationToken ct)
    {
        _started = false;
        CancelAutoHide();
        if (Interlocked.Exchange(ref _lifecycleCts, null) is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }

        _source.Changed -= OnSourceChanged;
        await _source.StopAsync(ct).ConfigureAwait(false);
        _currentNotification = null;
        _activityHub.Remove(ActivityId);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Requests Windows notification listener access from the user.</summary>
    public async Task<NotificationAccessState> RequestAccessAsync(CancellationToken ct = default)
    {
        _permissionPromptDismissed = false;
        _accessState = await _source.RequestAccessAsync(ct).ConfigureAwait(false);
        if (_started) { await RefreshAsync(isInitialBaseline: false, ct).ConfigureAwait(false); }
        else { StateChanged?.Invoke(this, EventArgs.Empty); }
        return _accessState;
    }

    /// <summary>Updates notification module settings and re-evaluates active display state.</summary>
    public async Task UpdateSettingsAsync(bool enabled, bool respectDoNotDisturb, IReadOnlyList<string> excludedApps, CancellationToken ct = default)
    {
        _settings = new IslandNotificationSettings
        {
            Enabled = enabled,
            RespectDoNotDisturb = respectDoNotDisturb,
            ExcludedApps = excludedApps.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        if (_started) { await RefreshAsync(isInitialBaseline: false, ct).ConfigureAwait(false); }
        else { StateChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Adds an app token to the exclusion list and hides active alerts from that app.</summary>
    public Task ExcludeAppAsync(string appToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appToken)) { return Task.CompletedTask; }
        var next = _settings.ExcludedApps.ToList();
        if (!next.Contains(appToken, StringComparer.OrdinalIgnoreCase)) { next.Add(appToken.Trim()); }
        return UpdateSettingsAsync(_settings.Enabled, _settings.RespectDoNotDisturb, next, ct);
    }

    /// <summary>Dismisses the active banner or permission notice from Island.</summary>
    public void DismissCurrent()
    {
        CancelAutoHide();
        if (_currentNotification is null && _accessState != NotificationAccessState.Allowed) { _permissionPromptDismissed = true; }
        _currentNotification = null;
        _activityHub.Remove(ActivityId);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Evaluates notifications, permissions, and Do Not Disturb filters.</summary>
    public async Task RefreshAsync(bool isInitialBaseline = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _accessState = _source.GetAccessState();
            var dndActive = _source.IsDoNotDisturbActive();

            if (!_settings.Enabled || (_settings.RespectDoNotDisturb && dndActive))
            {
                ClearPublishedState();
                return;
            }

            if (_accessState != NotificationAccessState.Allowed)
            {
                CancelAutoHide();
                _currentNotification = null;
                if (_permissionPromptDismissed) { _activityHub.Remove(ActivityId); }
                else { PublishPermissionNotice(); }
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            var items = await _source.GetNotificationsAsync(ct).ConfigureAwait(false);
            if (!_baselineCaptured && isInitialBaseline)
            {
                foreach (var item in items) { _seenIds.Add(item.Id); }
                _baselineCaptured = true;
                StateChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            _baselineCaptured = true;
            var newest = items.FirstOrDefault(item => !_seenIds.Contains(item.Id) && NotificationFilterEngine.ShouldDisplay(item, _settings, dndActive));
            foreach (var item in items) { _seenIds.Add(item.Id); }

            if (newest is not null)
            {
                _currentNotification = newest;
                PublishNotification(newest);
                ScheduleAutoHide();
            }
            else if (_currentNotification is not null && !NotificationFilterEngine.ShouldDisplay(_currentNotification, _settings, dndActive))
            {
                ClearPublishedState();
                return;
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops listening and releases synchronization primitives.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _gate.Dispose();
    }

    private void ClearPublishedState()
    {
        CancelAutoHide();
        _currentNotification = null;
        _activityHub.Remove(ActivityId);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSourceChanged(object? sender, EventArgs e)
    {
        var token = _lifecycleCts?.Token ?? new CancellationToken(true);
        if (!token.IsCancellationRequested)
        {
            _ = RefreshSafeAsync(token);
        }
    }

    private async Task RefreshSafeAsync(CancellationToken ct)
    {
        try { await RefreshAsync(isInitialBaseline: false, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Expected on service stop or rapid re-trigger. */ }
    }

    private void PublishPermissionNotice()
    {
        var denied = _accessState == NotificationAccessState.Denied;
        _activityHub.Update(new ActivityDescriptor(
            ActivityId,
            IslandModule.ModuleId,
            denied ? IslandStrings.Get("Island_Notifications_DeniedShort", "Notifications blocked") : IslandStrings.Get("Island_Notifications_PromptShort", "Allow notifications"),
            denied ? IslandStrings.Get("Island_Notifications_DeniedHelp", "Open Windows Settings > Privacy & security > Notifications.") : IslandStrings.Get("Island_Notifications_PromptHelp", "Click to allow Windows notifications in Island."),
            "\uEA8F",
            ActivityPriority.Low,
            ActivityState.WaitingForUser,
            CreateExpandedContent: _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
            OnPrimaryAction: () => _ = RequestAccessAsync()));
    }

    private void PublishNotification(SystemNotificationItem item) =>
        _activityHub.Update(new ActivityDescriptor(
            ActivityId,
            IslandModule.ModuleId,
            item.Title,
            string.IsNullOrWhiteSpace(item.Body) ? item.AppName : $"{item.AppName}: {item.Body}",
            "\uEA8F",
            ActivityPriority.High,
            ActivityState.WaitingForUser,
            CreateExpandedContent: _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
            OnPrimaryAction: DismissCurrent));

    private void ScheduleAutoHide()
    {
        CancelAutoHide();
        if (_lifecycleCts is null || _lifecycleCts.IsCancellationRequested) { return; }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifecycleCts.Token);
        _autoHideCts = cts;
        _ = AutoHideAsync(cts.Token);
    }

    private void CancelAutoHide()
    {
        if (Interlocked.Exchange(ref _autoHideCts, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task AutoHideAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(_bannerDuration, _timeProvider, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested) { DismissCurrent(); }
        }
        catch (OperationCanceledException) { /* Cancelled when replaced by a newer banner or stopped. */ }
    }
}
