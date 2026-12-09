namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Keeps the music bars in the collapsed pill in step with the Island state, the playback state and the on/off switch.
/// </summary>
internal sealed class CollapsedMusicBarsPresenter : IDisposable
{
    private readonly IslandViewModel _viewModel;
    private readonly MediaActivityPublisher _publisher;
    private readonly MusicBarsPreferences _preferences;
    private readonly MusicBarsView _bars;
    private bool _disposed;

    public CollapsedMusicBarsPresenter(
        IslandViewModel viewModel,
        MediaActivityPublisher publisher,
        MusicBarsPreferences preferences,
        MusicBarsView bars,
        IAudioLevelSource? levelSource = null)
    {
        _viewModel = viewModel;
        _publisher = publisher;
        _preferences = preferences;
        _bars = bars;
        _bars.LevelSource = levelSource;

        _viewModel.StateChanged += OnStateChanged;
        _publisher.StateChanged += OnStateChanged;
        _preferences.Changed += OnStateChanged;
        Update();
    }

    /// <summary>
    /// Unsubscribes and stops the bars. Call on the UI thread.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.StateChanged -= OnStateChanged;
        _publisher.StateChanged -= OnStateChanged;
        _preferences.Changed -= OnStateChanged;
        _bars.State = MusicBarsState.Hidden;
        _bars.LevelSource = null;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // Events come from media and hub threads; the bars live on the UI thread.
        _bars.DispatcherQueue?.TryEnqueue(Update);
    }

    private void Update()
    {
        if (_disposed)
        {
            return;
        }

        var featured = _viewModel.FeaturedActivity;
        var isMediaFeatured = featured is not null &&
                              string.Equals(featured.ModuleId, MediaActivityPublisher.ModuleId, StringComparison.Ordinal) &&
                              string.Equals(featured.Id, MediaActivityPublisher.ActivityId, StringComparison.Ordinal);

        _bars.State = MusicBarsMotion.ResolvePill(
            isMediaFeatured,
            _viewModel.IsExpanded,
            _viewModel.IsHiddenForFullscreen,
            _publisher.CurrentTrack?.PlaybackState,
            _preferences.IsEnabled,
            MusicBarsView.AnimationsEnabled);
    }
}
