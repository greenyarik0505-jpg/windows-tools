using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Media;

/// <summary>Coordinates opt-in synced lyrics loading with local disk caching for the active media track.</summary>
public sealed class MediaLyricsService : IAsyncDisposable
{
    internal const string SettingsSectionId = "island.lyrics";

    private readonly ILyricsProvider _provider;
    private readonly LocalLyricsCache _cache;
    private readonly ISettingsStore? _settingsStore;

    private MediaActivityPublisher? _publisher;
    private LyricsSettings _settings = new();
    private CancellationTokenSource? _fetchCts;
    private string? _activeKey;
    private TrackLyrics? _currentLyrics;
    private bool _started;

    /// <summary>Initializes a new instance of the <see cref="MediaLyricsService"/> class.</summary>
    public MediaLyricsService(
        ILyricsProvider? provider = null,
        ISettingsStore? settingsStore = null,
        string? cacheDirectory = null)
    {
        _provider = provider ?? new LrclibLyricsProvider();
        _cache = new LocalLyricsCache(cacheDirectory);
        _settingsStore = settingsStore;
    }

    /// <summary>Raised when active track lyrics or enabled state changes.</summary>
    public event EventHandler? LyricsChanged;

    /// <summary>Gets whether opt-in lyrics lookup is currently enabled (disabled by default).</summary>
    public bool IsEnabled => _settings.Enabled;

    /// <summary>Gets loaded synced lyrics for the active track, or <see langword="null"/> when unavailable.</summary>
    public TrackLyrics? CurrentLyrics => _currentLyrics;

    /// <summary>Loads persisted toggle settings and begins observing <paramref name="publisher"/>.</summary>
    public async Task StartAsync(MediaActivityPublisher? publisher, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new LyricsSettings(), ct).ConfigureAwait(false);
        }

        _publisher = publisher;
        if (_publisher is not null) { _publisher.StateChanged += OnMediaChanged; }
        _started = true;
        await RefreshForCurrentTrackAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Detaches media listeners, cancels active fetches, and clears state.</summary>
    public Task StopAsync()
    {
        _started = false;
        CancelPendingFetch();
        if (_publisher is not null)
        {
            _publisher.StateChanged -= OnMediaChanged;
            _publisher = null;
        }

        _activeKey = null;
        _currentLyrics = null;
        LyricsChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>Attaches a publisher after startup (when media starts asynchronously).</summary>
    public void AttachPublisher(MediaActivityPublisher? publisher)
    {
        if (_publisher == publisher) { return; }
        if (_publisher is not null) { _publisher.StateChanged -= OnMediaChanged; }
        _publisher = publisher;
        if (_publisher is not null && _started) { _publisher.StateChanged += OnMediaChanged; }
        _ = RefreshForCurrentTrackSafeAsync();
    }

    /// <summary>Enables or disables synced lyrics and saves the setting.</summary>
    public async Task SetEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        _settings = new LyricsSettings { Enabled = enabled };
        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        await RefreshForCurrentTrackAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Refreshes lyrics for the current track from cache or provider when enabled.</summary>
    public async Task RefreshForCurrentTrackAsync(CancellationToken ct = default)
    {
        var track = _publisher?.CurrentTrack;
        if (!_started || !_settings.Enabled || track is null || string.IsNullOrWhiteSpace(track.Title))
        {
            CancelPendingFetch();
            _activeKey = null;
            if (_currentLyrics is not null)
            {
                _currentLyrics = null;
                LyricsChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var key = LrcParser.BuildCacheKey(track.Artist, track.Title);
        if (string.Equals(_activeKey, key, StringComparison.Ordinal) && _currentLyrics is not null)
        {
            return;
        }

        CancelPendingFetch();
        _activeKey = key;
        _currentLyrics = null;
        LyricsChanged?.Invoke(this, EventArgs.Empty);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _fetchCts = cts;
        try
        {
            var cached = await _cache.TryGetAsync(key, cts.Token).ConfigureAwait(false);
            var resolved = cached ?? await _provider.FetchAsync(track.Artist, track.Title, track.Duration, cts.Token).ConfigureAwait(false);
            if (resolved is not null && cached is null)
            {
                await _cache.SaveAsync(resolved, cts.Token).ConfigureAwait(false);
            }

            if (!cts.IsCancellationRequested && string.Equals(_activeKey, key, StringComparison.Ordinal))
            {
                _currentLyrics = resolved;
                LyricsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) { /* Expected when track switches or module stops. */ }
    }

    /// <summary>Stops observation and disposes provider resources.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (_provider is IDisposable d) { d.Dispose(); }
    }

    private void OnMediaChanged(object? sender, EventArgs e) => _ = RefreshForCurrentTrackSafeAsync();

    private async Task RefreshForCurrentTrackSafeAsync()
    {
        try { await RefreshForCurrentTrackAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Cancelled safely on track transition. */ }
    }

    private void CancelPendingFetch()
    {
        if (Interlocked.Exchange(ref _fetchCts, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }
}
