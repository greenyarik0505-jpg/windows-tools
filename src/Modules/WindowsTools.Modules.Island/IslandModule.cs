using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Modules.Island.Media;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Optional top-screen Island overlay module displaying prioritized activities from other modules.
/// </summary>
public sealed partial class IslandModule : IModule, IAsyncDisposable
{
    private readonly IActivityHub _activityHub;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly ILogger<IslandOverlayWindow>? _logger;
    private readonly ILocalizationService? _localization;
    private readonly IMediaSessionSource? _injectedMediaSource;

    private IslandViewModel? _viewModel;
    private IslandOverlayWindow? _overlayWindow;
    private IMediaSessionSource? _mediaSource;
    private bool _ownsMediaSource;
    private MediaActivityPublisher? _mediaPublisher;
    private MediaExpandedView? _mediaExpandedView;
    private CancellationTokenSource? _mediaCts;
    private Task? _mediaStartTask;
    private EventHandler? _languageChangedHandler;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandModule"/> class.
    /// </summary>
    /// <param name="activityHub">Shared activity hub.</param>
    /// <param name="dispatcherQueue">Optional UI dispatcher queue; pass <c>null</c> in headless unit tests.</param>
    /// <param name="logger">Optional logger for overlay diagnostics.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    [ActivatorUtilitiesConstructor]
    public IslandModule(
        IActivityHub activityHub,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ILocalizationService? localization = null)
        : this(activityHub, mediaSessionSource: null, dispatcherQueue, logger, localization)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandModule"/> class with an explicit media session source.
    /// </summary>
    public IslandModule(
        IActivityHub activityHub,
        IMediaSessionSource? mediaSessionSource,
        DispatcherQueue? dispatcherQueue = null,
        ILogger<IslandOverlayWindow>? logger = null,
        ILocalizationService? localization = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _injectedMediaSource = mediaSessionSource;
        _dispatcherQueue = dispatcherQueue;
        _logger = logger;
        _localization = localization;
    }

    /// <inheritdoc />
    public string Id => "island";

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

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(this);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        IslandStrings.Configure(_localization);
        _viewModel ??= new IslandViewModel(_activityHub);
        StartMediaMonitoring();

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

            return CleanupOnFailureAsync(tcs.Task);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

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
                _mediaExpandedView = null;
                _viewModel?.Dispose();
                _viewModel = null;
                tcs.TrySetResult();
            }

            await tcs.Task.ConfigureAwait(false);
            return;
        }

        _mediaExpandedView = null;
        _viewModel?.Dispose();
        _viewModel = null;
    }

    private async Task CleanupOnFailureAsync(Task uiStartTask)
    {
        try
        {
            await uiStartTask.ConfigureAwait(false);
        }
        catch
        {
            await StopMediaMonitoringAsync(CancellationToken.None).ConfigureAwait(false);
            _mediaExpandedView = null;
            _viewModel?.Dispose();
            _viewModel = null;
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
        if (_localization is not null && _languageChangedHandler is null)
        {
            _languageChangedHandler = (_, _) => _mediaPublisher?.Refresh();
            _localization.LanguageChanged += _languageChangedHandler;
        }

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

        if (_localization is not null && _languageChangedHandler is not null)
        {
            _localization.LanguageChanged -= _languageChangedHandler;
            _languageChangedHandler = null;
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

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        return new ValueTask(StopAsync(CancellationToken.None));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media session source failed to start.")]
    private static partial void LogMediaStartFailed(ILogger logger, Exception ex);
}
