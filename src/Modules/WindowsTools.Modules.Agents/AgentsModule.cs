using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Dispatching;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Agents.Antigravity;
using WindowsTools.Modules.Agents.ClaudeCode;
using WindowsTools.Modules.Agents.Codex;
using WindowsTools.Modules.Agents.Notifications;
using WindowsTools.Modules.Agents.OpenCode;
using WindowsTools.Modules.Agents.Terminal;
using WindowsTools.Modules.Agents.ZCode;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// Observes local coding agents and publishes their live sessions as activities.
/// </summary>
public sealed class AgentsModule : IModule, IModuleSettingsProvider, IDisposable
{
    /// <summary>Settings section of the notification toggles.</summary>
    public const string NotificationSettingsSection = "agents.notifications";

    /// <summary>Settings section of the per-agent on/off toggles.</summary>
    public const string ProviderSettingsSection = "agents.providers";

    private readonly IActivityHub _activityHub;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ISettingsStore _settingsStore;
    private readonly FileSettingsStore? _ownedSettingsStore;
    private readonly AgentNotificationRules _rules = new();
    private readonly ITrayHost? _trayHost;
    private readonly DispatcherQueue? _dispatcher;
    private readonly Lock _trayGate = new();
    private IDisposable? _traySection;
    private AgentHub? _hub;
    private ClaudeHookListener? _hookListener;
    private IAgentNotifier? _notifier;
    private volatile AgentNotificationSettings _notificationSettings = new();
    private AgentProviderSettings _providerSettings = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="AgentsModule"/> class.
    /// </summary>
    /// <param name="activityHub">Hub the sessions are published to.</param>
    /// <param name="loggerFactory">Logger factory; logs never contain message content.</param>
    /// <param name="settingsStore">Store for the notification toggles; by default the app's settings folder.</param>
    /// <param name="trayHost">Tray flyout to show the sessions in; without it the section is not shown.</param>
    public AgentsModule(IActivityHub activityHub, ILoggerFactory? loggerFactory = null, ISettingsStore? settingsStore = null, ITrayHost? trayHost = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _trayHost = trayHost;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

        // Until the composition root passes the shared store, use the same folder: one file per section, so the
        // two instances never write the same file.
        if (settingsStore is null)
        {
            _ownedSettingsStore = new FileSettingsStore(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTools", "settings"),
                _loggerFactory.CreateLogger<FileSettingsStore>());
            settingsStore = _ownedSettingsStore;
        }

        _settingsStore = settingsStore;
    }

    /// <inheritdoc />
    public string Id => AgentHub.ModuleId;

    /// <summary>Gets the toast host to use instead of Windows App SDK toasts; for tests.</summary>
    internal Func<IAgentNotifier>? NotifierFactory { get; init; }

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        "AI Agents",
        "Live sessions, tokens and state of local coding agents.",
        IconGlyph: "",
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        _notificationSettings = await LoadNotificationSettingsAsync(ct).ConfigureAwait(false);
        _providerSettings = await LoadProviderSettingsAsync(ct).ConfigureAwait(false);
        _rules.Reset();
        _notifier = NotifierFactory?.Invoke() ?? new AppNotificationNotifier(_loggerFactory.CreateLogger<AppNotificationNotifier>());

        IAgentProvider[] providers =
        [
            new ClaudeCodeProvider(_loggerFactory.CreateLogger<ClaudeCodeProvider>()),
            new CodexProvider(_loggerFactory.CreateLogger<CodexProvider>()),
            new OpenCodeProvider(_loggerFactory.CreateLogger<OpenCodeProvider>()),
            new AntigravityProvider(_loggerFactory.CreateLogger<AntigravityProvider>()),
            new ZCodeProvider(_loggerFactory.CreateLogger<ZCodeProvider>()),
        ];

        var hub = new AgentHub(providers, _activityHub, _loggerFactory.CreateLogger<AgentHub>(), activateSession: ActivateSession);
        _notifier.SessionInvoked += OnToastInvoked;
        hub.SetDisabledAgents(_providerSettings.Disabled());
        _hub = hub;
        hub.Updated += OnHubUpdated;
        _hub.Start();

        if (_providerSettings.ClaudeCode)
        {
            StartHookListener(hub);
        }
    }

    // Listening costs one idle pipe wait; events only arrive if the user installed the Claude Code hooks.
    private void StartHookListener(AgentHub hub)
    {
        _hookListener = new ClaudeHookListener(hub.ApplyHookEvent, _loggerFactory.CreateLogger<ClaudeHookListener>());
        _hookListener.Start();
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct)
    {
        if (_hookListener is not null)
        {
            await _hookListener.StopAsync().ConfigureAwait(false);
            _hookListener = null;
        }

        SetTraySectionVisible(false);
        if (_hub is not null)
        {
            _hub.Updated -= OnHubUpdated;
            await _hub.StopAsync().ConfigureAwait(false);
            _hub = null;
        }

        if (_notifier is not null)
        {
            _notifier.SessionInvoked -= OnToastInvoked;
            _notifier.Dispose();
            _notifier = null;
        }
    }

    /// <summary>Loads the notification toggles, falling back to the defaults.</summary>
    internal Task<AgentNotificationSettings> LoadNotificationSettingsAsync(CancellationToken ct) =>
        _settingsStore.LoadAsync(NotificationSettingsSection, new AgentNotificationSettings(), ct);

    /// <summary>Applies new toggles at once and saves them.</summary>
    internal Task SaveNotificationSettingsAsync(AgentNotificationSettings settings)
    {
        _notificationSettings = settings.Clone();
        return _settingsStore.SaveAsync(NotificationSettingsSection, settings);
    }

    /// <summary>Loads the per-agent toggles, falling back to all on.</summary>
    internal Task<AgentProviderSettings> LoadProviderSettingsAsync(CancellationToken ct) =>
        _settingsStore.LoadAsync(ProviderSettingsSection, new AgentProviderSettings(), ct);

    /// <summary>Applies new per-agent toggles at once and saves them. Call on the UI thread.</summary>
    internal async Task SaveProviderSettingsAsync(AgentProviderSettings settings)
    {
        _providerSettings = settings.Clone();
        if (_hub is { } hub)
        {
            hub.SetDisabledAgents(_providerSettings.Disabled());
            if (settings.ClaudeCode && _hookListener is null)
            {
                StartHookListener(hub);
            }
            else if (!settings.ClaudeCode && _hookListener is { } listener)
            {
                _hookListener = null;
                await listener.StopAsync().ConfigureAwait(true);
            }
        }

        await _settingsStore.SaveAsync(ProviderSettingsSection, settings).ConfigureAwait(true);
    }

    private void OnToastInvoked(object? sender, string key) => ActivateSession(key);

    // Called on the UI thread by the Island or the tray flyout, or on a COM thread by a toast; process lookups run
    // off the UI thread. Windows lets this process take the foreground because the user just clicked one of its surfaces.
    internal void ActivateSession(string key)
    {
        var session = _hub?.Sessions.FirstOrDefault(s => string.Equals(AgentHub.SessionKey(s), key, StringComparison.OrdinalIgnoreCase));
        if (session is null)
        {
            return;
        }

        var jump = new TerminalJump(_loggerFactory.CreateLogger<TerminalJump>());
        _ = Task.Run(() => jump.Activate(session));
    }

    private void OnHubUpdated(object? sender, EventArgs e)
    {
        if (sender is not AgentHub hub)
        {
            return;
        }

        RequestTraySectionVisibility(hub.Sessions.Count > 0 || hub.Limits.Count > 0);
        if (_notifier is not { } notifier)
        {
            return;
        }

        foreach (var notification in _rules.Evaluate(hub.Sessions, hub.Limits, _notificationSettings, DateTimeOffset.UtcNow))
        {
            notifier.Show(notification);
        }
    }

    // Hub updates arrive on polling and hook threads; the tray section itself belongs to the UI thread.
    private void RequestTraySectionVisibility(bool visible)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            SetTraySectionVisible(visible);
        }
        else
        {
            _dispatcher.TryEnqueue(() => SetTraySectionVisible(visible));
        }
    }

    // The section exists only while there is something to show, so an empty flyout has no "AI agents" header.
    private void SetTraySectionVisible(bool visible)
    {
        if (_trayHost is null)
        {
            return;
        }

        lock (_trayGate)
        {
            if (visible == (_traySection is not null))
            {
                return;
            }

            if (!visible)
            {
                _traySection?.Dispose();
                _traySection = null;
                return;
            }

            _traySection = _trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId: Id,
                Title: AgentStrings.Get("Flyout_Title", "AI agents"),
                Order: 20,
                CreateContent: () => new AgentsTraySection(() => _hub, ActivateSession)));
        }
    }

    /// <inheritdoc />
    public object CreateSettingsContent() =>
        new AgentsSettingsView(new ClaudeHookInstaller(), this, _loggerFactory.CreateLogger<AgentsModule>());

    /// <inheritdoc />
    public void Dispose()
    {
        // Normally StopAsync has already run; this only guards against a skipped shutdown.
        _hookListener?.StopAsync().GetAwaiter().GetResult();
        _hookListener = null;
        _hub?.StopAsync().GetAwaiter().GetResult();
        _hub = null;
        _notifier?.Dispose();
        _notifier = null;
        SetTraySectionVisible(false);
        _ownedSettingsStore?.Dispose();
    }
}
