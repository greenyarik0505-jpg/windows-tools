using System.Runtime.InteropServices;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace WindowsTools.Modules.Island.Timers;

/// <summary>
/// Plays the standard Windows notification sound asynchronously when a timer finishes.
/// </summary>
public sealed class WindowsTimerAlertPlayer : ITimerAlertPlayer
{
    private const string _defaultNotificationWav = @"C:\Windows\Media\Windows Notify System Generic.wav";

    private readonly object _sync = new();
    private MediaPlayer? _player;
    private bool _disposed;

    /// <inheritdoc />
    public void PlayCompletedCue(TimerSessionRecord completedSession)
    {
        if (!File.Exists(_defaultNotificationWav))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed)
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
                    Source = MediaSource.CreateFromUri(new Uri(_defaultNotificationWav))
                };
                _player.Play();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }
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
        }
    }
}
