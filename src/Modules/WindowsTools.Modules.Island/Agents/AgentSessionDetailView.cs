using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Detailed session card shown inside the expanded Island when the user selects one AI agent session.
/// </summary>
internal sealed class AgentSessionDetailView : Grid
{
    private readonly Button _backButton;
    private readonly TextBlock _escHintText;
    private readonly Button _terminalButton;
    private readonly TextBlock _terminalButtonText;
    private readonly Ellipse _statusDot;
    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly TextBlock _modelLabelText;
    private readonly TextBlock _modelValueText;
    private readonly TextBlock _tokensLabelText;
    private readonly TextBlock _tokensValueText;
    private readonly TextBlock _cacheSplitText;
    private readonly TextBlock _costLabelText;
    private readonly TextBlock _costValueText;
    private readonly StackPanel _costBlock;
    private readonly TextBlock _stepsHeaderText;
    private readonly StackPanel _stepsList;
    private readonly List<(AgentStepEntry Entry, TextBlock ElapsedText)> _stepRows = [];

    private Action? _primaryAction;

    public AgentSessionDetailView(Action onBackRequested)
    {
        ArgumentNullException.ThrowIfNull(onBackRequested);

        RowSpacing = 8;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top toolbar: Back, Esc hint, optional Open terminal button.
        _backButton = new Button
        {
            Padding = new Thickness(8, 4, 10, 4),
            CornerRadius = new CornerRadius(8),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
        };
        var backContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        backContent.Children.Add(new FontIcon { Glyph = "\uE72B", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var backLabel = new TextBlock
        {
            Text = IslandStrings.Get("Island_Agents_BackButton", "Back"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        backContent.Children.Add(backLabel);
        _backButton.Content = backContent;
        _backButton.Click += (_, _) => onBackRequested();

        _escHintText = new TextBlock
        {
            Text = IslandStrings.Get("Island_Agents_DetailEscHint", "Esc to close"),
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };

        _terminalButtonText = new TextBlock
        {
            Text = IslandStrings.Get("Island_Agents_OpenTerminal", "Open terminal"),
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var terminalContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        terminalContent.Children.Add(new FontIcon { Glyph = "\uE756", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        terminalContent.Children.Add(_terminalButtonText);
        _terminalButton = new Button
        {
            Content = terminalContent,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(8),
            Visibility = Visibility.Collapsed,
        };
        _terminalButton.Click += (_, _) => _primaryAction?.Invoke();

        var toolbar = new Grid { ColumnSpacing = 8 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(_backButton, 0);
        SetColumn(_escHintText, 1);
        SetColumn(_terminalButton, 2);
        toolbar.Children.Add(_backButton);
        toolbar.Children.Add(_escHintText);
        toolbar.Children.Add(_terminalButton);
        SetRow(toolbar, 0);
        Children.Add(toolbar);

        // Session header: status dot + title + agent kind/status.
        _statusDot = new Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        _subtitleText = new TextBlock
        {
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        var headerTextStack = new StackPanel { Spacing = 1 };
        headerTextStack.Children.Add(_titleText);
        headerTextStack.Children.Add(_subtitleText);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(_statusDot, 0);
        SetColumn(headerTextStack, 1);
        header.Children.Add(_statusDot);
        header.Children.Add(headerTextStack);
        SetRow(header, 1);
        Children.Add(header);

        // Metadata card: model, token breakdown (in/out/cache), and cost (marked if estimate).
        var metricsCard = new Border
        {
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
        };
        var metricsStack = new StackPanel { Spacing = 6 };

        var modelAndCostRow = new Grid { ColumnSpacing = 12 };
        modelAndCostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modelAndCostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var modelBlock = new StackPanel { Spacing = 1 };
        _modelLabelText = new TextBlock
        {
            Opacity = 0.65,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _modelValueText = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        modelBlock.Children.Add(_modelLabelText);
        modelBlock.Children.Add(_modelValueText);

        _costBlock = new StackPanel { Spacing = 1, HorizontalAlignment = HorizontalAlignment.Right };
        _costLabelText = new TextBlock
        {
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _costValueText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _costBlock.Children.Add(_costLabelText);
        _costBlock.Children.Add(_costValueText);

        SetColumn(modelBlock, 0);
        SetColumn(_costBlock, 1);
        modelAndCostRow.Children.Add(modelBlock);
        modelAndCostRow.Children.Add(_costBlock);
        metricsStack.Children.Add(modelAndCostRow);

        var tokensBlock = new StackPanel { Spacing = 1 };
        _tokensLabelText = new TextBlock
        {
            Opacity = 0.65,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _tokensValueText = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _cacheSplitText = new TextBlock
        {
            Opacity = 0.7,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        tokensBlock.Children.Add(_tokensLabelText);
        tokensBlock.Children.Add(_tokensValueText);
        tokensBlock.Children.Add(_cacheSplitText);
        metricsStack.Children.Add(tokensBlock);

        metricsCard.Child = metricsStack;
        SetRow(metricsCard, 2);
        Children.Add(metricsCard);

        // Recent step history list.
        var stepsSection = new Grid { RowSpacing = 4 };
        stepsSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stepsSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _stepsHeaderText = new TextBlock
        {
            Opacity = 0.7,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _stepsList = new StackPanel { Spacing = 3 };
        var stepsScroller = new ScrollViewer
        {
            Content = _stepsList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        SetRow(_stepsHeaderText, 0);
        SetRow(stepsScroller, 1);
        stepsSection.Children.Add(_stepsHeaderText);
        stepsSection.Children.Add(stepsScroller);
        SetRow(stepsSection, 3);
        Children.Add(stepsSection);

        ApplyLocalizedStrings(backLabel);
    }

    public void FocusBackButton() => _backButton.Focus(FocusState.Programmatic);

    public void ApplyLocalizedStrings()
    {
        if (_backButton.Content is StackPanel panel && panel.Children.LastOrDefault() is TextBlock backLabel)
        {
            ApplyLocalizedStrings(backLabel);
        }
    }

    public void Bind(AgentSessionView session, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);

        _primaryAction = session.OnPrimaryAction;
        _terminalButton.Visibility = _primaryAction is null ? Visibility.Collapsed : Visibility.Visible;

        _statusDot.Fill = AgentsExpandedView.StatusBrush(session.Status);
        _titleText.Text = session.Title;

        var statusLabel = AgentDetailFormatter.FormatStatus(session.Status);
        _subtitleText.Text = string.IsNullOrWhiteSpace(session.AgentKind)
            ? statusLabel
            : $"{session.AgentKind} · {statusLabel}";

        _modelLabelText.Text = IslandStrings.Get("Island_Agents_ModelLabel", "Model");
        _modelValueText.Text = string.IsNullOrWhiteSpace(session.Model)
            ? IslandStrings.Get("Island_Agents_ModelUnknown", "Not reported")
            : session.Model;

        _tokensLabelText.Text = IslandStrings.Get("Island_Agents_TokensLabel", "Tokens");
        if (session.Tokens is { } tokens)
        {
            _tokensValueText.Text = AgentDetailFormatter.FormatTokenBreakdown(tokens);
            var split = AgentDetailFormatter.FormatCacheSplit(tokens);
            _cacheSplitText.Text = split ?? string.Empty;
            _cacheSplitText.Visibility = split is null ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            _tokensValueText.Text = IslandStrings.Get("Island_Agents_TokensUnavailable", "Not reported yet");
            _cacheSplitText.Visibility = Visibility.Collapsed;
        }

        if (session.CostUsd is { } cost)
        {
            _costLabelText.Text = IslandStrings.Get("Island_Agents_CostLabel", "Cost");
            _costValueText.Text = AgentDetailFormatter.FormatCost(cost, session.CostIsEstimate);
            _costBlock.Visibility = Visibility.Visible;
        }
        else
        {
            _costBlock.Visibility = Visibility.Collapsed;
        }

        _stepsHeaderText.Text = IslandStrings.Get("Island_Agents_StepsHeader", "Recent steps");
        RebuildSteps(session.RecentSteps, now);
    }

    public void UpdateElapsed(DateTimeOffset now)
    {
        foreach (var (entry, elapsedText) in _stepRows)
        {
            elapsedText.Text = AgentElapsedFormatter.Format(now - entry.ObservedAt);
        }
    }

    private void RebuildSteps(IReadOnlyList<AgentStepEntry>? steps, DateTimeOffset now)
    {
        _stepRows.Clear();
        _stepsList.Children.Clear();

        if (steps is null || steps.Count == 0)
        {
            return;
        }

        var fallbackLabel = IslandStrings.Get("Island_Agents_StepNoDetail", "Status updated");
        foreach (var step in steps)
        {
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = AgentsExpandedView.StatusBrush(step.Status),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var text = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(step.Detail) ? fallbackLabel : step.Detail,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            };
            var elapsed = new TextBlock
            {
                Text = AgentElapsedFormatter.Format(now - step.ObservedAt),
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            };

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumn(dot, 0);
            SetColumn(text, 1);
            SetColumn(elapsed, 2);
            row.Children.Add(dot);
            row.Children.Add(text);
            row.Children.Add(elapsed);

            _stepRows.Add((step, elapsed));
            _stepsList.Children.Add(row);
        }
    }

    private void ApplyLocalizedStrings(TextBlock backLabel)
    {
        var backText = IslandStrings.Get("Island_Agents_BackButton", "Back");
        backLabel.Text = backText;
        AutomationProperties.SetName(_backButton, backText);

        _escHintText.Text = IslandStrings.Get("Island_Agents_DetailEscHint", "Esc to close");
        var terminalText = IslandStrings.Get("Island_Agents_OpenTerminal", "Open terminal");
        _terminalButtonText.Text = terminalText;
        AutomationProperties.SetName(_terminalButton, terminalText);
    }
}
