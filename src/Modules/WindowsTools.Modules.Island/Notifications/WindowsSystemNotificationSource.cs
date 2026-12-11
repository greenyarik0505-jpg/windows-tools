using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Windows.UI.Shell;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Island.Notifications;

/// <summary>Reads Windows toast notifications and Focus / Do Not Disturb state without hooks or elevated privileges.</summary>
internal sealed class WindowsSystemNotificationSource : ISystemNotificationSource
{
    private const string _notificationsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string _toastsEnabledValue = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";

    private UserNotificationListener? _listener;
    private FocusSessionManager? _focusManager;
    private TypedEventHandler<UserNotificationListener, UserNotificationChangedEventArgs>? _notifHandler;
    private TypedEventHandler<FocusSessionManager, object>? _focusHandler;

    public event EventHandler? Changed;

    public NotificationAccessState GetAccessState()
    {
        try { return MapAccessStatus((_listener ?? UserNotificationListener.Current).GetAccessStatus()); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException) { return NotificationAccessState.Unsupported; }
    }

    public async Task<NotificationAccessState> RequestAccessAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var listener = _listener ?? UserNotificationListener.Current;
            var status = listener.GetAccessStatus();
            if (status == UserNotificationListenerAccessStatus.Unspecified)
            {
                status = await listener.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
            }

            var mapped = MapAccessStatus(status);
            Changed?.Invoke(this, EventArgs.Empty);
            return mapped;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException) { return NotificationAccessState.Unsupported; }
    }

    public bool IsDoNotDisturbActive()
    {
        try
        {
            if (FocusSessionManager.IsSupported && FocusSessionManager.GetDefault().IsFocusActive)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException) { /* Secondary DND checks follow below. */ }

        if (OverlayWindowInterop.IsFullscreenApplicationActive(0))
        {
            return true;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_notificationsKey);
            return key?.GetValue(_toastsEnabledValue) is int enabled && enabled == 0;
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or Win32Exception) { return false; }
    }

    public async Task<IReadOnlyList<SystemNotificationItem>> GetNotificationsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var listener = _listener ?? UserNotificationListener.Current;
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            {
                return [];
            }

            var raw = await listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(ct).ConfigureAwait(false);
            return raw.Select(TryMapNotification).OfType<SystemNotificationItem>().OrderByDescending(n => n.ReceivedAtUtc).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException) { return []; }
    }

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            _listener = UserNotificationListener.Current;
            _notifHandler = (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            _listener.NotificationChanged += _notifHandler;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException) { _listener = null; _notifHandler = null; }

        try
        {
            if (FocusSessionManager.IsSupported)
            {
                _focusManager = FocusSessionManager.GetDefault();
                _focusHandler = (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                _focusManager.IsFocusActiveChanged += _focusHandler;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException) { _focusManager = null; _focusHandler = null; }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        if (_listener is not null && _notifHandler is not null)
        {
            try { _listener.NotificationChanged -= _notifHandler; }
            catch (COMException) { /* Listener already detached during host shutdown. */ }
            _notifHandler = null;
            _listener = null;
        }

        if (_focusManager is not null && _focusHandler is not null)
        {
            try { _focusManager.IsFocusActiveChanged -= _focusHandler; }
            catch (COMException) { /* Focus manager already detached during host shutdown. */ }
            _focusHandler = null;
            _focusManager = null;
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));

    private static SystemNotificationItem? TryMapNotification(UserNotification notification)
    {
        var appId = string.Empty;
        var appName = string.Empty;
        try { appId = notification.AppInfo?.AppUserModelId ?? string.Empty; appName = notification.AppInfo?.DisplayInfo?.DisplayName ?? string.Empty; }
        catch (COMException) { /* System toasts may omit package AppInfo metadata. */ }

        var title = string.Empty;
        var body = string.Empty;
        try
        {
            var binding = notification.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var textList = binding?.GetTextElements().Select(e => e.Text?.Trim()).Where(t => !string.IsNullOrEmpty(t)).ToList();
            if (textList is { Count: > 0 })
            {
                title = textList[0]!;
                if (textList.Count > 1) { body = string.Join(" — ", textList.Skip(1)); }
            }
        }
        catch (COMException) { /* Ignore expired or malformed toast visual bindings. */ }

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)) { return null; }
        var resolvedApp = string.IsNullOrWhiteSpace(appName) ? (!string.IsNullOrWhiteSpace(appId) ? appId : "Windows") : appName;
        return new SystemNotificationItem(notification.Id, appId, resolvedApp, string.IsNullOrWhiteSpace(title) ? resolvedApp : title, body, notification.CreationTime);
    }

    private static NotificationAccessState MapAccessStatus(UserNotificationListenerAccessStatus status) => status switch
    {
        UserNotificationListenerAccessStatus.Allowed => NotificationAccessState.Allowed,
        UserNotificationListenerAccessStatus.Denied => NotificationAccessState.Denied,
        _ => NotificationAccessState.Unspecified
    };
}
