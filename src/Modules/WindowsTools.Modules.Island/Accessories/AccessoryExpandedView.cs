using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsTools.Modules.Island.Accessories;

/// <summary>Expanded Island card showing accessory battery/connection status and dismiss control.</summary>
internal sealed class AccessoryExpandedView : StackPanel
{
    private readonly AccessoryMonitorService _service;
    private readonly StackPanel _rowsPanel = new() { Spacing = 6 };

    public AccessoryExpandedView(AccessoryMonitorService service)
    {
        _service = service;
        Spacing = 6;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_rowsPanel);
        Loaded += (_, _) => { _service.StateChanged += OnStateChanged; Rebuild(); };
        Unloaded += (_, _) => _service.StateChanged -= OnStateChanged;
        Rebuild();
    }

    public void Refresh() => _ = DispatcherQueue?.TryEnqueue(Rebuild);

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();

    private void Rebuild()
    {
        _rowsPanel.Children.Clear();
        var subtle = Application.Current.Resources["SubtleButtonStyle"] as Style;
        var banner = _service.ActiveBanner;
        var connected = _service.GetConnectedDevices();

        if (banner is not null)
        {
            _rowsPanel.Children.Add(BuildBannerRow(banner, subtle));
        }

        foreach (var dev in connected)
        {
            if (banner is not null && string.Equals(banner.Device.Id, dev.Id, StringComparison.Ordinal))
            {
                continue;
            }

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new FontIcon { Glyph = AccessoryClassifier.GetGlyph(dev.Kind), FontSize = 13, Opacity = 0.8 });
            var nameText = new TextBlock { Text = dev.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);

            var status = dev.BatteryPercent is int pct
                ? string.Create(CultureInfo.InvariantCulture, $"{pct}%")
                : IslandStrings.Get("Island_Accessory_Connected", "Connected");
            var valText = new TextBlock { Text = status, FontSize = 12, Opacity = 0.75 };
            Grid.SetColumn(valText, 2);
            row.Children.Add(valText);
            _rowsPanel.Children.Add(row);
        }

        if (IsLoaded && _rowsPanel.Children.Count > 0)
        {
            IslandAnimations.FadeSlideStagger(_rowsPanel.Children, fromOffsetY: 6f);
        }
    }

    private StackPanel BuildBannerRow(AccessoryBannerState banner, Style? subtleStyle)
    {
        var dev = banner.Device;
        var container = new StackPanel { Spacing = 4 };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new FontIcon { Glyph = AccessoryClassifier.GetGlyph(dev.Kind), FontSize = 14 });
        var info = new StackPanel { Spacing = 1 };
        info.Children.Add(new TextBlock { Text = dev.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });

        var detail = banner.AlertKind == AccessoryAlertKind.LowBattery && dev.BatteryPercent is int lowPct
            ? IslandStrings.Get("Island_Accessory_LowBattery", "Low battery: {0}%").Replace("{0}", lowPct.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            : dev.BatteryPercent is int pct
                ? $"{IslandStrings.Get("Island_Accessory_Connected", "Connected")} · {pct}%"
                : IslandStrings.Get("Island_Accessory_Connected", "Connected");
        info.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.75 });
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        var dismissBtn = new Button
        {
            Style = subtleStyle,
            Padding = new Thickness(8, 3, 8, 3),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }
        };
        ToolTipService.SetToolTip(dismissBtn, IslandStrings.Get("Island_Accessory_DismissTooltip", "Dismiss"));
        dismissBtn.Click += (_, _) => _service.DismissBanner();
        IslandAnimations.AttachTactileFeedback(dismissBtn, hoverScale: 1.08f, pressScale: 0.9f);
        Grid.SetColumn(dismissBtn, 2);
        row.Children.Add(dismissBtn);

        container.Children.Add(row);
        if (dev.BatteryPercent is int barPct)
        {
            container.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = barPct });
        }

        return container;
    }
}
