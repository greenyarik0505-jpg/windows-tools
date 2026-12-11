using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WindowsTools.Modules.Island.Timers;

/// <summary>
/// Plays a completion chime and shows a Windows toast notification when a timer finishes.
/// </summary>
public sealed class WindowsTimerAlertPlayer : ITimerAlertPlayer
{
    private readonly Lock _sync = new();
    private MediaPlayer? _player;
    private bool _toastRegistered;
    private bool _disposed;

    /// <inheritdoc />
    public void PlayCompletedCue(TimerSessionRecord completedSession)
    {
        var label = string.IsNullOrWhiteSpace(completedSession.Label)
            ? IslandStrings.Get("Island_Timer_DefaultLabel", "Timer")
            : completedSession.Label;
        var title = string.Concat(IslandStrings.Get("Island_Timer_CompletedPrefix", "Done"), " · ", label);
        var body = IslandStrings.Get("Island_Timer_NotificationBody", "Your timer has finished.");

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            PlaySoundLocked();
            ShowToastLocked(title, body);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _player?.Dispose();
            _player = null;

            if (_toastRegistered)
            {
                try
                {
                    AppNotificationManager.Default.Unregister();
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                }

                _toastRegistered = false;
            }
        }
    }

    private void PlaySoundLocked()
    {
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windowsDir))
        {
            return;
        }

        var wavPath = Path.Combine(windowsDir, "Media", "Windows Notify System Generic.wav");
        if (!File.Exists(wavPath))
        {
            return;
        }

        try
        {
            _player?.Dispose();
            _player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Alerts,
                Volume = 0.85,
                Source = MediaSource.CreateFromUri(new Uri(wavPath))
            };
            _player.Play();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
        }
    }

    private void ShowToastLocked(string title, string body)
    {
        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                return;
            }

            if (!_toastRegistered)
            {
                AppNotificationManager.Default.Register();
                _toastRegistered = true;
            }

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(body)
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
        }
    }
}
