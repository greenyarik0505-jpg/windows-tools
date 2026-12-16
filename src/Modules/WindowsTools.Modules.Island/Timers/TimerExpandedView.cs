using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsTools.Modules.Island.Timers;

/// <summary>
/// Compact expanded Island card content for controlling timers, stopwatch, and focus sessions.
/// </summary>
internal sealed class TimerExpandedView : StackPanel
{
    private readonly IslandTimerService _service;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _secondarySummaryText;
    private readonly Button _primaryActionButton;
    private readonly FontIcon _primaryActionIcon;
    private readonly TextBlock _primaryActionText;
    private readonly Button _extendButton;
    private readonly Button _nextPhaseButton;
    private readonly Button _dismissButton;

    private string? _primaryId;
    private ClockMode _primaryMode;
    private ClockSessionState _primaryState;

    public TimerExpandedView(IslandTimerService service)
    {
        _service = service;

        Spacing = 6;
        VerticalAlignment = VerticalAlignment.Center;

        _progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Visibility = Visibility.Collapsed
        };

        _secondarySummaryText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed
        };

        var subtleStyle = Application.Current.Resources["SubtleButtonStyle"] as Style;

        _primaryActionIcon = new FontIcon { Glyph = "\uE769", FontSize = 12 };
        _primaryActionText = new TextBlock { FontSize = 12 };
        var primaryPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        primaryPanel.Children.Add(_primaryActionIcon);
        primaryPanel.Children.Add(_primaryActionText);

        _primaryActionButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(10, 4, 10, 4),
            Content = primaryPanel
        };
        _primaryActionButton.Click += OnPrimaryActionClicked;

        _extendButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 4, 8, 4),
            Content = IslandStrings.Get("Island_Timer_PlusOneMin", "+1m")
        };
        _extendButton.Click += OnExtendClicked;

        _nextPhaseButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 4, 8, 4),
            Content = IslandStrings.Get("Island_Timer_NextPhase", "Next")
        };
        _nextPhaseButton.Click += OnNextPhaseClicked;

        _dismissButton = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 4, 8, 4),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }
        };
        ToolTipService.SetToolTip(_dismissButton, IslandStrings.Get("Island_Timer_DismissTooltip", "Remove timer"));
        _dismissButton.Click += OnDismissClicked;
        IslandAnimations.AttachTactileFeedback(_primaryActionButton, hoverScale: 1.05f, pressScale: 0.93f);
        IslandAnimations.AttachTactileFeedback(_extendButton, hoverScale: 1.05f, pressScale: 0.93f);
        IslandAnimations.AttachTactileFeedback(_nextPhaseButton, hoverScale: 1.05f, pressScale: 0.93f);
        IslandAnimations.AttachTactileFeedback(_dismissButton, hoverScale: 1.08f, pressScale: 0.9f);

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        actionsRow.Children.Add(_primaryActionButton);
        actionsRow.Children.Add(_extendButton);
        actionsRow.Children.Add(_nextPhaseButton);
        actionsRow.Children.Add(_dismissButton);

        Children.Add(_progressBar);
        Children.Add(_secondarySummaryText);
        Children.Add(actionsRow);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        UpdateFromService();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _service.StateChanged += OnServiceStateChanged;
        UpdateFromService();
        IslandAnimations.FadeSlideStagger(Children, fromOffsetY: 8f);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _service.StateChanged -= OnServiceStateChanged;
    }

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(UpdateFromService);
    }

    private void UpdateFromService()
    {
        var snapshots = _service.GetSnapshots();
        if (snapshots.Count == 0)
        {
            _primaryId = null;
            _progressBar.Visibility = Visibility.Collapsed;
            _secondarySummaryText.Visibility = Visibility.Collapsed;
            return;
        }

        var primary = snapshots[0];
        _primaryId = primary.Id;
        _primaryMode = primary.Mode;
        _primaryState = primary.State;

        if (primary.Progress is double progress)
        {
            _progressBar.Value = Math.Clamp(progress, 0.0, 1.0);
            _progressBar.Visibility = Visibility.Visible;
        }
        else
        {
            _progressBar.Visibility = Visibility.Collapsed;
        }

        if (snapshots.Count > 1)
        {
            var next = snapshots[1];
            var time = IslandTimerService.FormatDuration(
                next.DisplayDuration,
                roundUp: next.Mode != ClockMode.Stopwatch);
            _secondarySummaryText.Text = $"{next.Label}: {time}";
            _secondarySummaryText.Visibility = Visibility.Visible;
        }
        else
        {
            _secondarySummaryText.Visibility = Visibility.Collapsed;
        }

        if (primary.State == ClockSessionState.Completed)
        {
            if (primary.Mode is ClockMode.FocusWork or ClockMode.FocusBreak)
            {
                _primaryActionIcon.Glyph = "\uE893";
                _primaryActionText.Text = primary.Mode == ClockMode.FocusWork
                    ? IslandStrings.Get("Island_Timer_StartBreak", "Start break")
                    : IslandStrings.Get("Island_Timer_StartFocus", "Focus");
            }
            else
            {
                _primaryActionIcon.Glyph = "\uE73E";
                _primaryActionText.Text = IslandStrings.Get("Island_Timer_DoneAction", "Dismiss");
            }
        }
        else if (primary.State == ClockSessionState.Running)
        {
            _primaryActionIcon.Glyph = "\uE769";
            _primaryActionText.Text = IslandStrings.Get("Island_Timer_PauseAction", "Pause");
        }
        else
        {
            _primaryActionIcon.Glyph = "\uE768";
            _primaryActionText.Text = IslandStrings.Get("Island_Timer_ResumeAction", "Resume");
        }

        _extendButton.Visibility = primary.Mode == ClockMode.Stopwatch
            ? Visibility.Collapsed
            : Visibility.Visible;

        _nextPhaseButton.Visibility = (primary.Mode is ClockMode.FocusWork or ClockMode.FocusBreak) &&
                                      primary.State != ClockSessionState.Completed
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnPrimaryActionClicked(object sender, RoutedEventArgs e)
    {
        if (_primaryId is null)
        {
            return;
        }

        if (_primaryState == ClockSessionState.Completed)
        {
            if (_primaryMode is ClockMode.FocusWork or ClockMode.FocusBreak)
            {
                _ = _service.AdvanceFocusPhaseAsync(_primaryId);
            }
            else
            {
                _ = _service.RemoveAsync(_primaryId);
            }

            return;
        }

        _ = _primaryState == ClockSessionState.Running
            ? _service.PauseAsync(_primaryId)
            : _service.ResumeAsync(_primaryId);
    }

    private void OnExtendClicked(object sender, RoutedEventArgs e)
    {
        if (_primaryId is not null)
        {
            _ = _service.ExtendAsync(_primaryId, TimeSpan.FromMinutes(1));
        }
    }

    private void OnNextPhaseClicked(object sender, RoutedEventArgs e)
    {
        if (_primaryId is not null)
        {
            _ = _service.AdvanceFocusPhaseAsync(_primaryId);
        }
    }

    private void OnDismissClicked(object sender, RoutedEventArgs e)
    {
        if (_primaryId is not null)
        {
            _ = _service.RemoveAsync(_primaryId);
        }
    }
}
