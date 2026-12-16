using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace WindowsTools.Modules.Island.Media;

/// <summary>
/// Small equalizer-style bars. They move while <see cref="State"/> is <see cref="MusicBarsState.Animating"/> and the
/// control is loaded; otherwise every animation and poll is stopped.
/// </summary>
/// <remarks>
/// Without a <see cref="LevelSource"/> the bars play a looping decorative animation on the compositor thread.
/// With one, a <see cref="MusicBarsLevelPump"/> polls it about 30 times per second in the background and the newest
/// levels are applied on the UI thread.
/// </remarks>
public sealed partial class MusicBarsView : Grid
{
    private const int _barCount = 4;
    private const int _framesPerLoop = 24;
    private const double _barWidth = 2;
    private const double _barSpacing = 1.4;
    private const double _barsHeight = 12;

    private static readonly TimeSpan _settleDuration = TimeSpan.FromMilliseconds(260);
    private static readonly Lazy<float[][]> _loopKeyFrames = new(() => MusicBarsMotion.BuildLoopKeyFrames(
        new SyntheticAudioLevelSource(),
        _barCount,
        SyntheticAudioLevelSource.LoopDuration,
        _framesPerLoop));

    private static readonly Lazy<UISettings?> _uiSettings = new(static () =>
    {
        try
        {
            return new UISettings();
        }
        catch (Exception)
        {
            return null;
        }
    });

    private readonly Rectangle[] _bars = new Rectangle[_barCount];
    private readonly Visual[] _visuals = new Visual[_barCount];
    private MusicBarsState _state = MusicBarsState.Resting;
    private IAudioLevelSource? _levelSource;
    private MusicBarsLevelPump? _pump;
    private bool _isAnimating;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicBarsView"/> class.
    /// </summary>
    public MusicBarsView()
    {
        Width = (_barCount * _barWidth) + ((_barCount - 1) * _barSpacing);
        Height = _barsHeight;
        IsHitTestVisible = false;

        var brush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        for (var i = 0; i < _barCount; i++)
        {
            var bar = new Rectangle
            {
                Width = _barWidth,
                Height = _barsHeight,
                RadiusX = _barWidth / 2,
                RadiusY = _barWidth / 2,
                Fill = brush,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(i * (_barWidth + _barSpacing), 0, 0, 0),
            };

            // Scale from the bottom edge so bars grow upwards.
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            visual.CenterPoint = new Vector3((float)(_barWidth / 2), (float)_barsHeight, 0);
            visual.Scale = new Vector3(1, MusicBarsMotion.RestLevel, 1);

            _bars[i] = bar;
            _visuals[i] = visual;
            Children.Add(bar);
        }

        Loaded += (_, _) => Sync();
        Unloaded += (_, _) => StopAnimations(settle: false);
    }

    /// <summary>
    /// Gets a value indicating whether Windows animation effects are turned on.
    /// </summary>
    public static bool AnimationsEnabled
    {
        get
        {
            try
            {
                return _uiSettings.Value?.AnimationsEnabled ?? true;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Gets or sets the bars state. <see cref="MusicBarsState.Hidden"/> collapses the control.
    /// </summary>
    public MusicBarsState State
    {
        get => _state;
        set
        {
            _state = value;
            Visibility = value == MusicBarsState.Hidden ? Visibility.Collapsed : Visibility.Visible;
            Sync();
        }
    }

    /// <summary>
    /// Gets or sets the source of live levels. <c>null</c> plays the decorative loop.
    /// </summary>
    public IAudioLevelSource? LevelSource
    {
        get => _levelSource;
        set
        {
            if (ReferenceEquals(_levelSource, value))
            {
                return;
            }

            StopAnimations(settle: false);
            _pump?.Dispose();
            _pump = null;
            _levelSource = value;
            Sync();
        }
    }

    private void Sync()
    {
        if (_state == MusicBarsState.Animating && IsLoaded && AnimationsEnabled)
        {
            StartAnimations();
        }
        else
        {
            StopAnimations(settle: _state == MusicBarsState.Resting && IsLoaded && AnimationsEnabled);
        }
    }

    private void StartAnimations()
    {
        if (_isAnimating)
        {
            return;
        }

        _isAnimating = true;
        if (_levelSource is not null && DispatcherQueue is { } dispatcherQueue)
        {
            // The pump always queues the same callback, so wrap it once instead of allocating a handler 30 times a second.
            DispatcherQueueHandler? handler = null;
            _pump ??= new MusicBarsLevelPump(
                _levelSource,
                _barCount,
                apply => dispatcherQueue.TryEnqueue(handler ??= new DispatcherQueueHandler(apply)),
                ApplyLevels);
            _pump.Start();
            return;
        }

        var frames = _loopKeyFrames.Value;
        for (var i = 0; i < _barCount; i++)
        {
            var visual = ElementCompositionPreview.GetElementVisual(_bars[i]);
            var compositor = visual.Compositor;
            var easing = compositor.CreateLinearEasingFunction();
            var animation = compositor.CreateScalarKeyFrameAnimation();
            var keyFrames = frames[i];
            for (var frame = 0; frame < keyFrames.Length; frame++)
            {
                animation.InsertKeyFrame(frame / (float)(keyFrames.Length - 1), keyFrames[frame], easing);
            }

            animation.Duration = SyntheticAudioLevelSource.LoopDuration;
            animation.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale.Y", animation);
        }
    }

    private void ApplyLevels(float[] levels)
    {
        if (!_isAnimating)
        {
            return;
        }

        for (var i = 0; i < _barCount; i++)
        {
            _visuals[i].Scale = new Vector3(1, Math.Clamp(levels[i], 0f, 1f), 1);
        }
    }

    private void StopAnimations(bool settle)
    {
        _isAnimating = false;
        _pump?.Stop();
        foreach (var visual in _visuals)
        {
            visual.StopAnimation("Scale.Y");
            if (!settle)
            {
                visual.Scale = new Vector3(1, MusicBarsMotion.RestLevel, 1);
                continue;
            }

            // A short one-shot animation lowers the bars from wherever they stopped; nothing keeps running afterwards.
            var compositor = visual.Compositor;
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertExpressionKeyFrame(0f, "this.StartingValue");
            animation.InsertKeyFrame(1f, MusicBarsMotion.RestLevel);
            animation.Duration = _settleDuration;
            visual.StartAnimation("Scale.Y", animation);
        }
    }
}
