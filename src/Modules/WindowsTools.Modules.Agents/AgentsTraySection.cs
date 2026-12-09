using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// The "AI agents" section of the tray flyout: one clickable row per live session, plan limit bars and a "today" line.
/// It listens to the hub only while the flyout is on screen, so a hidden flyout costs nothing.
/// </summary>
internal sealed partial class AgentsTraySection : StackPanel
{
    private static readonly Color _waitingColor = Color.FromArgb(255, 0xFF, 0xD2, 0x3F);

    private readonly Func<AgentHub?> _hub;
    private readonly Action<string> _activate;
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _animate = new UISettings().AnimationsEnabled;
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly StackPanel _limits = new() { Spacing = 8 };
    private readonly TextBlock _today = Caption();
    private readonly Dictionary<string, RowView> _rowViews = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AgentFlyoutLimit> _shownLimits = [];
    private XamlRoot? _root;
    private AgentHub? _subscribed;
    private int _renderQueued;

    public AgentsTraySection(Func<AgentHub?> hub, Action<string> activate)
    {
        _hub = hub;
        _activate = activate;
        _dispatcher = DispatcherQueue;
        Spacing = 10;
        Children.Add(_rows);
        Children.Add(_limits);
        Children.Add(_today);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Render();
    }

    private static TextBlock Caption() => new()
    {
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _root = XamlRoot;
        _root.Changed += OnRootChanged;
        UpdateSubscription();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            _root = null;
        }

        UpdateSubscription();
    }

    // The flyout hides its window instead of unloading the content, so visibility comes from the XamlRoot.
    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        var wasSubscribed = _subscribed is not null;
        UpdateSubscription();
        if (!wasSubscribed && _subscribed is not null)
        {
            Render();
        }
    }

    private void UpdateSubscription()
    {
        var visible = _root?.IsHostVisible == true;
        if (visible && _subscribed is null && _hub() is { } hub)
        {
            _subscribed = hub;
            hub.Updated += OnHubUpdated;
        }
        else if (!visible && _subscribed is not null)
        {
            _subscribed.Updated -= OnHubUpdated;
            _subscribed = null;
        }
    }

    // Raised on the polling or hook thread; several updates in a row collapse into one render.
    private void OnHubUpdated(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
        {
            _dispatcher.TryEnqueue(() =>
            {
                Volatile.Write(ref _renderQueued, 0);
                Render();
            });
        }
    }

    private void Render()
    {
        var hub = _hub();
        var summary = hub is null
            ? new AgentsFlyoutSummary([], [], null)
            : AgentsFlyoutSummary.Build(hub.Sessions, hub.Limits, DateTimeOffset.UtcNow, TimeZoneInfo.Local);

        RenderRows(summary.Rows);
        if (!summary.Limits.SequenceEqual(_shownLimits))
        {
            _shownLimits = summary.Limits;
            _limits.Children.Clear();
            foreach (var limit in summary.Limits)
            {
                _limits.Children.Add(LimitView(limit));
            }
        }

        _limits.Visibility = summary.Limits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _today.Text = summary.Today ?? string.Empty;
        _today.Visibility = summary.Today is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // Rows are updated in place, so the row under the pointer keeps its hover state while values change.
    private void RenderRows(IReadOnlyList<AgentFlyoutRow> rows)
    {
        var ordered = new List<UIElement>(rows.Count);
        foreach (var row in rows)
        {
            if (!_rowViews.TryGetValue(row.Key, out var view))
            {
                view = new RowView(row.Key, _activate);
                _rowViews[row.Key] = view;
                FadeIn(view.Button);
            }

            view.Update(row);
            ordered.Add(view.Button);
        }

        foreach (var gone in _rowViews.Keys.Except(rows.Select(r => r.Key), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _rowViews.Remove(gone);
        }

        if (!_rows.Children.SequenceEqual(ordered))
        {
            _rows.Children.Clear();
            foreach (var element in ordered)
            {
                _rows.Children.Add(element);
            }
        }

        _rows.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Grid LimitView(AgentFlyoutLimit limit)
    {
        var grid = new Grid { RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var label = Caption();
        label.Text = limit.Label;
        var value = Caption();
        value.Text = limit.Value;
        Grid.SetColumn(value, 1);

        var bar = new ProgressBar { Maximum = 1, Value = limit.Fraction };
        if (limit.Level != PlanLimitLevel.Normal)
        {
            bar.Foreground = (Brush)Application.Current.Resources[
                limit.Level == PlanLimitLevel.Critical ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush"];
        }

        Grid.SetRow(bar, 1);
        Grid.SetColumnSpan(bar, 2);
        AutomationProperties.SetName(bar, limit.Label + ", " + limit.Value);

        grid.Children.Add(label);
        grid.Children.Add(value);
        grid.Children.Add(bar);
        return grid;
    }

    // Short decelerating rise, as Fluent entrances do; skipped when the user turned animations off in Windows.
    private void FadeIn(UIElement element)
    {
        if (!_animate)
        {
            return;
        }

        var shift = new TranslateTransform { Y = 6 };
        element.RenderTransform = shift;
        element.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(250));
        var fade = new DoubleAnimation { To = 1, Duration = duration, EasingFunction = ease };
        var rise = new DoubleAnimation { To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
        Storyboard.SetTarget(rise, shift);
        Storyboard.SetTargetProperty(rise, nameof(TranslateTransform.Y));
        var storyboard = new Storyboard();
        storyboard.Children.Add(fade);
        storyboard.Children.Add(rise);
        storyboard.Begin();
    }

    private sealed class RowView
    {
        private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        private readonly TextBlock _title = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _status = Caption();
        private readonly TextBlock _cost = Caption();
        private AgentSessionState? _state;

        public RowView(string key, Action<string> activate)
        {
            var text = new StackPanel();
            text.Children.Add(_title);
            text.Children.Add(_status);
            Grid.SetColumn(text, 1);
            _cost.VerticalAlignment = VerticalAlignment.Center;
            _cost.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_cost, 2);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(_dot);
            grid.Children.Add(text);
            grid.Children.Add(_cost);

            Button = new Button
            {
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            Button.Click += (_, _) => activate(key);
            AutomationProperties.SetAutomationId(Button, "AgentsFlyoutSession");
        }

        public Button Button { get; }

        public void Update(AgentFlyoutRow row)
        {
            _title.Text = row.Title;
            _status.Text = row.Agent + " · " + row.Status;
            _cost.Text = row.Cost ?? string.Empty;
            _cost.Visibility = row.Cost is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(Button, string.Join(", ", row.Title, row.Agent, row.Status));
            if (_state != row.State)
            {
                _state = row.State;
                _dot.Fill = row.State switch
                {
                    AgentSessionState.WaitingForUser => new SolidColorBrush(_waitingColor),
                    AgentSessionState.Working => (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
                    _ => (Brush)Application.Current.Resources["ControlStrongFillColorDefaultBrush"],
                };
            }
        }
    }
}
