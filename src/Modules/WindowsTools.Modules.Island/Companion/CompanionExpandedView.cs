using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WindowsTools.Modules.Island.Companion;

/// <summary>Minimalist animated mascot view rendered inside Island's expanded card.</summary>
internal sealed class CompanionExpandedView : StackPanel
{
    private readonly IslandCompanionService _service;
    private readonly Border _bodyShape;
    private readonly Ellipse _leftEye;
    private readonly Ellipse _rightEye;
    private readonly TextBlock _moodText;
    private readonly Button _waveButton;
    private readonly DispatcherTimer _animTimer;
    private int _tick;

    public CompanionExpandedView(IslandCompanionService service)
    {
        _service = service;
        Orientation = Orientation.Horizontal;
        Spacing = 10;
        VerticalAlignment = VerticalAlignment.Center;

        _leftEye = new Ellipse { Width = 4, Height = 5, Fill = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        _rightEye = new Ellipse { Width = 4, Height = 5, Fill = new SolidColorBrush(Microsoft.UI.Colors.Black) };
        Canvas.SetLeft(_leftEye, 9);
        Canvas.SetTop(_leftEye, 11);
        Canvas.SetLeft(_rightEye, 19);
        Canvas.SetTop(_rightEye, 11);

        var face = new Canvas { Width = 32, Height = 28, Children = { _leftEye, _rightEye } };
        _bodyShape = new Border
        {
            Width = 32,
            Height = 28,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 130, 210, 255)),
            Child = face,
            RenderTransform = new TranslateTransform()
        };

        _moodText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        };

        _waveButton = new Button
        {
            Content = IslandStrings.Get("Island_Companion_WaveAction", "Say hi"),
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11
        };
        _waveButton.Click += (_, _) =>
        {
            IslandAnimations.BounceScale(_bodyShape, peakScale: 1.2f);
            _service.WaveGreeting();
        };
        IslandAnimations.AttachTactileFeedback(_waveButton, hoverScale: 1.06f, pressScale: 0.92f);

        Children.Add(_bodyShape);
        Children.Add(_moodText);
        Children.Add(_waveButton);

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _animTimer.Tick += (_, _) => StepFrame();

        Loaded += (_, _) =>
        {
            _service.StateChanged += OnStateChanged;
            if (!_animTimer.IsEnabled)
            {
                _animTimer.Start();
            }

            Refresh();
            IslandAnimations.FadeSlideStagger(Children, fromOffsetY: 6f);
        };

        Unloaded += (_, _) =>
        {
            _animTimer.Stop();
            _service.StateChanged -= OnStateChanged;
        };

        Refresh();
    }

    public void Refresh()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            _ = DispatcherQueue.TryEnqueue(Refresh);
            return;
        }

        var snap = _service.Snapshot;
        _moodText.Text = IslandStrings.Get(snap.HeadlineKey, snap.DefaultHeadline);
        var color = snap.Mood switch
        {
            CompanionMood.Celebrating => Windows.UI.Color.FromArgb(255, 116, 224, 152),
            CompanionMood.Concerned => Windows.UI.Color.FromArgb(255, 255, 136, 136),
            CompanionMood.Curious => Windows.UI.Color.FromArgb(255, 255, 214, 112),
            CompanionMood.Greeting => Windows.UI.Color.FromArgb(255, 166, 216, 255),
            _ => Windows.UI.Color.FromArgb(255, 140, 196, 255)
        };
        _bodyShape.Background = new SolidColorBrush(color);
    }

    private void StepFrame()
    {
        _tick = (_tick + 1) % 12;
        var blink = _tick == 10;
        var eyeHeight = blink ? 1.5 : (_service.Snapshot.Mood == CompanionMood.Celebrating ? 6 : 5);
        _leftEye.Height = eyeHeight;
        _rightEye.Height = eyeHeight;

        if (_bodyShape.RenderTransform is TranslateTransform transform)
        {
            transform.Y = _service.Snapshot.Mood switch
            {
                CompanionMood.Celebrating => _tick % 2 == 0 ? -3 : 0,
                CompanionMood.Greeting => _tick % 2 == 0 ? -2 : 0,
                _ => _tick % 4 < 2 ? -1 : 0
            };
        }
    }

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();
}
