using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace WindowsTools.Modules.Agents.Notifications;

/// <summary>
/// Shows agent toasts. Abstracted so the rules can be tested and the toast host can move to a shared service later.
/// </summary>
public interface IAgentNotifier : IDisposable
{
    /// <summary>Occurs when the user clicks a session toast; the argument is <see cref="AgentNotificationRules.Key"/>.</summary>
    event EventHandler<string>? SessionInvoked;

    /// <summary>Shows a toast. Never throws: a toast that cannot be shown is only logged.</summary>
    void Show(AgentNotification notification);
}

/// <summary>Localized toast text. Only session title, agent, state, durations and percentages.</summary>
internal static class AgentNotificationText
{
    public static (string Title, string Body) Build(AgentNotification notification) => notification.Kind switch
    {
        AgentNotificationKind.NeedsYou => (
            notification.Session?.Title ?? string.Empty,
            AgentStrings.Format("Notify_NeedsYou", "{0} needs you", AgentHub.AgentDisplayName(notification.Agent))),
        AgentNotificationKind.TurnFinished => (
            notification.Session?.Title ?? string.Empty,
            AgentStrings.Format("Notify_Finished", "{0} finished after {1}", AgentHub.AgentDisplayName(notification.Agent), Duration(notification.TurnDuration ?? TimeSpan.Zero))),
        _ => (
            AgentStrings.Format("Limit_Title", "{0} plan limits", AgentHub.AgentDisplayName(notification.Agent)),
            AgentStrings.Format(
                "Notify_Limit",
                "{0} limit is {1} used",
                AgentHub.WindowName(notification.Window?.WindowMinutes),
                AgentStrings.Percent(notification.Window?.UsedPercent ?? 0, estimate: false))),
    };

    public static string Duration(TimeSpan duration) => duration.TotalMinutes >= 1
        ? AgentStrings.Format("Limit_Minutes", "{0} min", ((int)duration.TotalMinutes).ToString(CultureInfo.CurrentCulture))
        : AgentStrings.Format("Notify_Seconds", "{0} s", ((int)duration.TotalSeconds).ToString(CultureInfo.CurrentCulture));
}

/// <summary>
/// Windows App SDK toasts. Registration happens on the first toast, so a user who turned every toast off never
/// registers the app with the notification platform. Windows itself applies Do Not Disturb and Focus.
/// </summary>
internal sealed partial class AppNotificationNotifier : IAgentNotifier
{
    private const string _sessionArgument = "agentSession";

    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private bool _registered;
    private bool _subscribed;
    private bool _disposed;

    public AppNotificationNotifier(ILogger logger) => _logger = logger;

    public event EventHandler<string>? SessionInvoked;

    public void Show(AgentNotification notification)
    {
        var (title, body) = AgentNotificationText.Build(notification);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (!AppNotificationManager.IsSupported())
                {
                    return;
                }

                EnsureRegistered();
                var builder = new AppNotificationBuilder().AddText(title).AddText(body);
                if (notification.Session is { } session)
                {
                    builder.AddArgument(_sessionArgument, AgentNotificationRules.Key(session));
                }

                AppNotificationManager.Default.Show(builder.BuildNotification());
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                LogShowFailed(_logger, notification.Kind, ex);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_subscribed)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
                _subscribed = false;
            }

            // Not unregistering: the registration is per process and other modules (Island timers) share it.
        }
    }

    // Caller holds _gate.
    private void EnsureRegistered()
    {
        if (!_subscribed)
        {
            // The click event only reaches handlers attached before Register.
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            _subscribed = true;
        }

        if (_registered)
        {
            return;
        }

        _registered = true;
        try
        {
            AppNotificationManager.Default.Register();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // Another module of this process may have registered first; showing still works then.
            LogRegisterFailed(_logger, ex);
        }
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (args.Arguments.TryGetValue(_sessionArgument, out var key) && !string.IsNullOrEmpty(key))
        {
            SessionInvoked?.Invoke(this, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not show an agent notification of kind {Kind}.")]
    private static partial void LogShowFailed(ILogger logger, AgentNotificationKind kind, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "App notification registration failed; it may already be registered by this process.")]
    private static partial void LogRegisterFailed(ILogger logger, Exception exception);
}
