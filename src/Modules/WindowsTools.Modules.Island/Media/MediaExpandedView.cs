using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Compact expanded Island card content displaying artwork, transport controls, seek bar, and source switching.
/// </summary>
internal sealed class MediaExpandedView : Grid
{
    private readonly MediaActivityPublisher _publisher;
    private readonly MusicBarsPreferences _barsPreferences;
    private readonly MusicBarsView _bars;
    private readonly Button _barsButton;
    private readonly MediaLyricsService? _lyricsService;
    private readonly Image _artworkImage;
    private readonly FontIcon _artworkFallbackIcon;
    private readonly Button _previousButton;
    private readonly Button _playPauseButton;
    private readonly FontIcon _playPauseIcon;
    private readonly Button _nextButton;
    private readonly Button _sourceSwitchButton;
    private readonly TextBlock _sourceSwitchText;
    private readonly Grid _timelineRow;
    private readonly TextBlock _elapsedText;
    private readonly Slider _seekSlider;
    private readonly TextBlock _durationText;
    private readonly TextBlock _lyricLineText;
    private readonly StackPanel _upNextPanel;
    private readonly TextBlock _upNextListText;
    private readonly DispatcherTimer _tickTimer;

    private byte[]? _lastThumbnailBytes;
    private bool _isUpdatingSlider;
    private CancellationTokenSource? _seekDebounceCts;

    public MediaExpandedView(
        MediaActivityPublisher publisher,
        MusicBarsPreferences barsPreferences,
        IAudioLevelSource? barsLevelSource = null,
        MediaLyricsService? lyricsService = null)
    {
        _publisher = publisher;
        _barsPreferences = barsPreferences;
        _lyricsService = lyricsService;

        RowSpacing = 4;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var controlsRow = new Grid { ColumnSpacing = 8 };
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controlsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _artworkImage = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };

        _artworkFallbackIcon = new FontIcon
        {
            Glyph = "\uE8D6",
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var artworkGrid = new Grid();
        artworkGrid.Children.Add(_artworkFallbackIcon);
        artworkGrid.Children.Add(_artworkImage);

        var artworkBorder = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = artworkGrid
        };
        SetColumn(artworkBorder, 0);
        controlsRow.Children.Add(artworkBorder);

        var subtleStyle = Application.Current.Resources["SubtleButtonStyle"] as Style;

        _previousButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 5, 8, 5),
            Content = new FontIcon { Glyph = "\uE892", FontSize = 13 }
        };
        ToolTipService.SetToolTip(_previousButton, IslandStrings.Get("Island_Media_PreviousTooltip", "Previous"));
        _previousButton.Click += OnPreviousClicked;

        _playPauseIcon = new FontIcon { Glyph = "\uE769", FontSize = 14 };
        _playPauseButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(10, 5, 10, 5),
            Content = _playPauseIcon
        };
        ToolTipService.SetToolTip(_playPauseButton, IslandStrings.Get("Island_Media_PlayPauseTooltip", "Play / Pause"));
        _playPauseButton.Click += OnPlayPauseClicked;

        _nextButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 5, 8, 5),
            Content = new FontIcon { Glyph = "\uE893", FontSize = 13 }
        };
        ToolTipService.SetToolTip(_nextButton, IslandStrings.Get("Island_Media_NextTooltip", "Next"));
        _nextButton.Click += OnNextClicked;

        var transportPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        transportPanel.Children.Add(_previousButton);
        transportPanel.Children.Add(_playPauseButton);
        transportPanel.Children.Add(_nextButton);
        SetColumn(transportPanel, 1);
        controlsRow.Children.Add(transportPanel);

        _sourceSwitchText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            MaxWidth = 72,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var sourcePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };
        sourcePanel.Children.Add(new FontIcon { Glyph = "\uE8AB", FontSize = 11 });
        sourcePanel.Children.Add(_sourceSwitchText);

        _sourceSwitchButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Content = sourcePanel
        };
        ToolTipService.SetToolTip(
            _sourceSwitchButton,
            IslandStrings.Get("Island_Media_SwitchSourceTooltip", "Switch media source"));
        _sourceSwitchButton.Click += OnSwitchSourceClicked;
        SetColumn(_sourceSwitchButton, 3);
        controlsRow.Children.Add(_sourceSwitchButton);

        // The bars double as the on/off switch, so the setting lives right where its effect is visible.
        _bars = new MusicBarsView { LevelSource = barsLevelSource };
        _barsButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 6, 8, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = _bars
        };
        _barsButton.Click += OnBarsClicked;
        IslandAnimations.AttachTactileFeedback(_previousButton, hoverScale: 1.08f, pressScale: 0.9f);
        IslandAnimations.AttachTactileFeedback(_playPauseButton, hoverScale: 1.08f, pressScale: 0.9f);
        IslandAnimations.AttachTactileFeedback(_nextButton, hoverScale: 1.08f, pressScale: 0.9f);
        IslandAnimations.AttachTactileFeedback(_sourceSwitchButton, hoverScale: 1.04f, pressScale: 0.94f);
        IslandAnimations.AttachTactileFeedback(_barsButton, hoverScale: 1.06f, pressScale: 0.92f);
        SetColumn(_barsButton, 2);
        controlsRow.Children.Add(_barsButton);

        SetRow(controlsRow, 0);
        Children.Add(controlsRow);

        _elapsedText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 34
        };

        _seekSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 1,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -6, 0, -6)
        };
        _seekSlider.ValueChanged += OnSeekSliderValueChanged;

        _durationText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 34,
            HorizontalTextAlignment = TextAlignment.End
        };

        _timelineRow = new Grid { ColumnSpacing = 8 };
        _timelineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _timelineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _timelineRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_elapsedText, 0);
        SetColumn(_seekSlider, 1);
        SetColumn(_durationText, 2);
        _timelineRow.Children.Add(_elapsedText);
        _timelineRow.Children.Add(_seekSlider);
        _timelineRow.Children.Add(_durationText);

        SetRow(_timelineRow, 1);
        Children.Add(_timelineRow);

        _lyricLineText = new TextBlock
        {
            FontSize = 11.5,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0.85,
            Visibility = Visibility.Collapsed
        };
        SetRow(_lyricLineText, 2);
        Children.Add(_lyricLineText);

        _upNextListText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.85,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _upNextPanel = new StackPanel
        {
            Spacing = 2,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new TextBlock
                {
                    Text = IslandStrings.Get("Island_Media_UpNextHeader", "Up next"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Opacity = 0.7
                },
                _upNextListText
            }
        };

        SetRow(_upNextPanel, 3);
        Children.Add(_upNextPanel);

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _tickTimer.Tick += OnTickTimerTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        UpdateFromPublisher();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _publisher.StateChanged += OnPublisherStateChanged;
        _barsPreferences.Changed += OnPublisherStateChanged;
        if (_lyricsService is not null) { _lyricsService.LyricsChanged += OnPublisherStateChanged; }
        UpdateFromPublisher();
        IslandAnimations.FadeSlideStagger(Children, fromOffsetY: 8f);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _publisher.StateChanged -= OnPublisherStateChanged;
        _barsPreferences.Changed -= OnPublisherStateChanged;
        if (_lyricsService is not null) { _lyricsService.LyricsChanged -= OnPublisherStateChanged; }
        _tickTimer.Stop();
        _seekDebounceCts?.Cancel();
        _seekDebounceCts?.Dispose();
        _seekDebounceCts = null;
    }

    private void OnPublisherStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateFromPublisher);
    }

    private void OnTickTimerTick(object? sender, object e)
    {
        UpdateTimeline(_publisher.CurrentTrack);
    }

    private void UpdateFromPublisher()
    {
        var track = _publisher.CurrentTrack;
        UpdateBars(track);
        if (track is null)
        {
            _tickTimer.Stop();
            return;
        }

        _playPauseIcon.Glyph = track.PlaybackState == MediaPlaybackState.Playing ? "\uE769" : "\uE768";
        _playPauseButton.IsEnabled = track.PlaybackState == MediaPlaybackState.Playing ? track.CanPause : track.CanPlay;
        _previousButton.IsEnabled = track.CanPrevious;
        _nextButton.IsEnabled = track.CanNext;

        var sessions = _publisher.AvailableSessions;
        if (sessions.Count > 1)
        {
            _sourceSwitchText.Text = string.IsNullOrWhiteSpace(track.SourceDisplayName)
                ? IslandStrings.Get("Island_Media_SourceLabel", "Source")
                : track.SourceDisplayName;
            _sourceSwitchButton.Visibility = Visibility.Visible;
        }
        else
        {
            _sourceSwitchButton.Visibility = Visibility.Collapsed;
        }

        UpdateThumbnail(track.ThumbnailBytes);
        UpdateTimeline(track);

        if (MediaTrackInfo.ShouldShowUpNext(track))
        {
            _upNextListText.Text = string.Join(Environment.NewLine, track.UpNextTracks!.Take(3));
            _upNextPanel.Visibility = Visibility.Visible;
        }
        else
        {
            _upNextListText.Text = string.Empty;
            _upNextPanel.Visibility = Visibility.Collapsed;
        }

        if (IsLoaded && track.PlaybackState == MediaPlaybackState.Playing && track.Duration > TimeSpan.Zero)
        {
            if (!_tickTimer.IsEnabled)
            {
                _tickTimer.Start();
            }
        }
        else
        {
            _tickTimer.Stop();
        }
    }

    private void UpdateBars(MediaTrackInfo? track)
    {
        var enabled = _barsPreferences.IsEnabled;
        _bars.State = MusicBarsMotion.ResolveCard(track?.PlaybackState, enabled, MusicBarsView.AnimationsEnabled);
        _barsButton.Visibility = _bars.Visibility;
        _barsButton.Opacity = enabled ? 1.0 : 0.45;

        var label = enabled
            ? IslandStrings.Get("Island_Media_BarsOnTooltip", "Music bars: on. Click to turn off")
            : IslandStrings.Get("Island_Media_BarsOffTooltip", "Music bars: off. Click to turn on");
        ToolTipService.SetToolTip(_barsButton, label);
        AutomationProperties.SetName(_barsButton, label);
    }

    private void UpdateTimeline(MediaTrackInfo? track)
    {
        if (track is null || track.Duration <= TimeSpan.Zero)
        {
            _timelineRow.Visibility = Visibility.Collapsed;
            return;
        }

        _timelineRow.Visibility = Visibility.Visible;
        var durationSeconds = Math.Max(1.0, track.Duration.TotalSeconds);
        var position = track.GetEffectivePosition(DateTimeOffset.UtcNow);

        _elapsedText.Text = FormatTime(position);
        _durationText.Text = FormatTime(track.Duration);
        _seekSlider.IsEnabled = track.CanSeek;

        if (_seekDebounceCts is null)
        {
            _isUpdatingSlider = true;
            try
            {
                _seekSlider.Maximum = durationSeconds;
                _seekSlider.Value = Math.Clamp(position.TotalSeconds, 0.0, durationSeconds);
            }
            finally
            {
                _isUpdatingSlider = false;
            }
        }

        var lyricLine = _lyricsService?.CurrentLyrics?.GetActiveLine(position);
        if (!string.IsNullOrWhiteSpace(lyricLine))
        {
            _lyricLineText.Text = lyricLine;
            _lyricLineText.Visibility = Visibility.Visible;
        }
        else
        {
            _lyricLineText.Text = string.Empty;
            _lyricLineText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateThumbnail(byte[]? thumbnailBytes)
    {
        if (ReferenceEquals(_lastThumbnailBytes, thumbnailBytes))
        {
            return;
        }

        _lastThumbnailBytes = thumbnailBytes;
        if (thumbnailBytes is null || thumbnailBytes.Length == 0)
        {
            _artworkImage.Source = null;
            _artworkImage.Visibility = Visibility.Collapsed;
            _artworkFallbackIcon.Visibility = Visibility.Visible;
            return;
        }

        _ = LoadArtworkAsync(thumbnailBytes);
    }

    private async Task LoadArtworkAsync(byte[] bytes)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);

            if (!ReferenceEquals(_lastThumbnailBytes, bytes))
            {
                return;
            }

            var bitmap = new BitmapImage
            {
                DecodePixelWidth = 96
            };
            await bitmap.SetSourceAsync(stream);

            if (ReferenceEquals(_lastThumbnailBytes, bytes))
            {
                _artworkImage.Source = bitmap;
                _artworkImage.Visibility = Visibility.Visible;
                _artworkFallbackIcon.Visibility = Visibility.Collapsed;
                if (IsLoaded)
                {
                    IslandAnimations.PopIn(_artworkImage, fromScale: 0.88f, overshootScale: 1.06f);
                }
            }
        }
        catch
        {
            if (ReferenceEquals(_lastThumbnailBytes, bytes))
            {
                _artworkImage.Source = null;
                _artworkImage.Visibility = Visibility.Collapsed;
                _artworkFallbackIcon.Visibility = Visibility.Visible;
            }
        }
    }

    private void OnPreviousClicked(object sender, RoutedEventArgs e)
    {
        _ = _publisher.PreviousAsync();
    }

    private void OnPlayPauseClicked(object sender, RoutedEventArgs e)
    {
        _ = _publisher.TogglePlayPauseAsync();
    }

    private void OnNextClicked(object sender, RoutedEventArgs e)
    {
        _ = _publisher.NextAsync();
    }

    private void OnBarsClicked(object sender, RoutedEventArgs e)
    {
        _ = ToggleBarsAsync();
    }

    private async Task ToggleBarsAsync()
    {
        try
        {
            await _barsPreferences.SetEnabledAsync(!_barsPreferences.IsEnabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // The switch still applies for this session; only saving it failed.
        }
    }

    private void OnSwitchSourceClicked(object sender, RoutedEventArgs e)
    {
        _publisher.SelectNextSource();
    }

    private void OnSeekSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingSlider)
        {
            return;
        }

        _elapsedText.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));

        _seekDebounceCts?.Cancel();
        _seekDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _seekDebounceCts = cts;
        _ = DebouncedSeekAsync(e.NewValue, cts);
    }

    private async Task DebouncedSeekAsync(double targetSeconds, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(180, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                await _publisher.SeekAsync(TimeSpan.FromSeconds(targetSeconds), cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_seekDebounceCts, cts))
            {
                _seekDebounceCts = null;
            }

            cts.Dispose();
        }
    }

    private static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        return value.TotalHours >= 1
            ? string.Format(
                CultureInfo.InvariantCulture,
                "{0}:{1:D2}:{2:D2}",
                (int)value.TotalHours,
                value.Minutes,
                value.Seconds)
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0}:{1:D2}",
                (int)value.TotalMinutes,
                value.Seconds);
    }
}
