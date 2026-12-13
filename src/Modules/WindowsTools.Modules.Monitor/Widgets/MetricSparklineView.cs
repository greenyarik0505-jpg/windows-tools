using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Monitor.Widgets;

/// <summary>Shared WinUI sparkline chart control that skips redraws when hidden or unloaded.</summary>
internal sealed class MetricSparklineControl : UserControl
{
    private const double _chartWidth = 140;
    private const double _chartHeight = 32;

    private readonly TextBlock _titleText = new() { FontSize = 11, Opacity = 0.75 };
    private readonly TextBlock _valueText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Polyline _line = new()
    {
        Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 76, 194, 255)),
        StrokeThickness = 1.75
    };

    private IReadOnlyList<double> _pendingHistory = [];
    private double _pendingMin;
    private double _pendingMax = 100;
    private bool _dirty;

    public MetricSparklineControl()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_titleText, 0);
        Grid.SetColumn(_valueText, 1);
        header.Children.Add(_titleText);
        header.Children.Add(_valueText);

        var canvas = new Canvas { Width = _chartWidth, Height = _chartHeight, Children = { _line } };
        Content = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = new StackPanel { Spacing = 4, Children = { header, canvas } }
        };

        Loaded += (_, _) =>
        {
            if (_dirty)
            {
                RedrawIfVisible();
            }
        };
    }

    /// <summary>Gets how many actual UI redraws occurred (tracks visibility-gating behavior).</summary>
    internal int RedrawCount { get; private set; }

    public void Update(string title, string valueText, IReadOnlyList<double> history, double minRange, double maxRange)
    {
        _titleText.Text = title;
        _valueText.Text = valueText;
        _pendingHistory = history;
        _pendingMin = minRange;
        _pendingMax = maxRange;
        _dirty = true;
        RedrawIfVisible();
    }

    private void RedrawIfVisible()
    {
        if (!IsLoaded || Visibility != Visibility.Visible)
        {
            return;
        }

        _dirty = false;
        var points = new PointCollection();
        foreach (var (x, y) in MetricHistorySeries.ComputeCoordinates(_pendingHistory, _chartWidth, _chartHeight, _pendingMin, _pendingMax))
        {
            points.Add(new Windows.Foundation.Point(x, y));
        }

        _line.Points = points;
        RedrawCount++;
    }
}

/// <summary>Compact Monitor widget section displaying pinned mini-charts and quick pin toggles.</summary>
internal sealed class MonitorWidgetsPanel : StackPanel
{
    private readonly MonitorWidgetsService _service;
    private readonly ILocalizationService _localization;
    private readonly StackPanel _chartsPanel = new() { Spacing = 6 };
    private readonly Dictionary<PinnedMetricId, MetricSparklineControl> _controls = [];
    private string _renderedSignature = string.Empty;
    private XamlRoot? _trackedRoot;
    private bool _flyoutVisible;

    public MonitorWidgetsPanel(MonitorWidgetsService service, ILocalizationService localization)
    {
        _service = service;
        _localization = localization;
        Spacing = 8;

        var chipsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var metric in Enum.GetValues<PinnedMetricId>())
        {
            var btn = new ToggleButton
            {
                Content = _service.GetMetricTitle(metric),
                IsChecked = _service.IsPinned(metric),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 11
            };
            var captured = metric;
            btn.Click += async (_, _) => await _service.ToggleFlyoutPinAsync(captured);
            chipsRow.Children.Add(btn);
        }

        var islandToggle = new ToggleSwitch
        {
            Header = _localization.GetString(MonitorModule.ModuleId, "Widget_PinToIslandToggle"),
            IsOn = _service.Settings.PublishToIsland
        };
        islandToggle.Toggled += async (_, _) => await _service.SetIslandWidgetAsync(islandToggle.IsOn, _service.Settings.IslandMetric);

        Children.Add(new TextBlock
        {
            Text = _localization.GetString(MonitorModule.ModuleId, "Widget_SectionHeader"),
            Opacity = 0.75,
            FontWeight = FontWeights.SemiBold
        });
        Children.Add(chipsRow);
        Children.Add(_chartsPanel);
        Children.Add(islandToggle);

        Loaded += (_, _) =>
        {
            _service.Updated += OnUpdated;
            if (XamlRoot is not null)
            {
                _trackedRoot = XamlRoot;
                _trackedRoot.Changed += OnRootChanged;
                UpdateFlyoutVisibility(_trackedRoot.IsHostVisible);
            }
            else
            {
                UpdateFlyoutVisibility(true);
            }

            Render();
        };
        Unloaded += (_, _) =>
        {
            _service.Updated -= OnUpdated;
            if (_trackedRoot is not null)
            {
                _trackedRoot.Changed -= OnRootChanged;
                _trackedRoot = null;
            }

            UpdateFlyoutVisibility(false);
        };

        Render();
    }

    private void UpdateFlyoutVisibility(bool visible)
    {
        if (visible == _flyoutVisible)
        {
            return;
        }

        _flyoutVisible = visible;
        _service.SetFlyoutVisible(visible);
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        UpdateFlyoutVisibility(sender.IsHostVisible);
        if (sender.IsHostVisible)
        {
            Render();
        }
    }

    private void OnUpdated(object? sender, EventArgs e) => DispatcherQueue?.TryEnqueue(() =>
    {
        if (XamlRoot?.IsHostVisible == true)
        {
            Render();
        }
    });

    private void Render()
    {
        var active = new List<PinnedMetricId>(4);
        foreach (var metric in Enum.GetValues<PinnedMetricId>())
        {
            if (!_service.IsPinned(metric))
            {
                continue;
            }

            var (sample, _) = _service.GetMetricData(metric);
            if (sample is not null)
            {
                active.Add(metric);
            }
        }

        var signature = string.Join(',', active);
        if (!string.Equals(signature, _renderedSignature, StringComparison.Ordinal))
        {
            _renderedSignature = signature;
            _chartsPanel.Children.Clear();
            foreach (var metric in active)
            {
                if (!_controls.TryGetValue(metric, out var control))
                {
                    control = new MetricSparklineControl();
                    _controls[metric] = control;
                }

                _chartsPanel.Children.Add(control);
            }
        }

        foreach (var metric in active)
        {
            var (sample, history) = _service.GetMetricData(metric);
            if (sample is not null && _controls.TryGetValue(metric, out var control))
            {
                control.Update(_service.GetMetricTitle(metric), sample.ValueText, history, sample.MinRange, sample.MaxRange);
            }
        }
    }
}
