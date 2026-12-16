using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Snap;

/// <summary>
/// Settings UI for custom snap zones: edit the normalized rectangles saved for the monitor under the cursor.
/// Built in code so the module needs no XAML compiler.
/// </summary>
internal sealed class SnapSettingsView(
    CustomZoneStore zoneStore,
    ISnapWindowBackend backend,
    ILocalizationService localization)
{
    private readonly StackPanel _zoneList = new() { Spacing = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };

    private MonitorLayoutKey? _key;

    public StackPanel Create()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = L("Zones_Title"), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = L("Zones_Explain"), TextWrapping = TextWrapping.Wrap });

        if (backend.TryGetMonitorAtCursor(out var monitorBounds, out var workArea, out var dpi))
        {
            _key = SnapModule.CreateMonitorKey(monitorBounds, workArea, dpi);
            panel.Children.Add(new TextBlock
            {
                Text = $"{L("Zones_Monitor")}: {monitorBounds.Width}x{monitorBounds.Height} @ {dpi} dpi"
            });

            var header = new Grid { ColumnSpacing = 6 };
            for (var i = 0; i < 5; i++)
            {
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            }

            header.Children.Add(Header(L("Zones_X"), 0));
            header.Children.Add(Header(L("Zones_Y"), 1));
            header.Children.Add(Header(L("Zones_Width"), 2));
            header.Children.Add(Header(L("Zones_Height"), 3));
            panel.Children.Add(header);

            foreach (var zone in zoneStore.GetZones(_key))
            {
                AddZoneRow(zone);
            }
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = L("Zones_NoMonitor"), TextWrapping = TextWrapping.Wrap });
        }

        var add = new Button { Content = L("Zones_Add") };
        add.Click += (_, _) => AddZoneRow(new NormalizedZone(Guid.NewGuid().ToString("N"), 0, 0, 0.5, 0.5));

        var save = new Button { Content = L("Zones_Save") };
        save.Click += async (_, _) => await SaveAsync();

        panel.Children.Add(_zoneList);
        panel.Children.Add(add);
        panel.Children.Add(save);
        panel.Children.Add(_status);
        return panel;
    }

    private void AddZoneRow(NormalizedZone zone)
    {
        var row = new ZoneRow(zone.Id, NumberBox(zone.X), NumberBox(zone.Y), NumberBox(zone.Width), NumberBox(zone.Height));

        var grid = new Grid { ColumnSpacing = 6, Tag = row };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < 4; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        grid.Children.Add(row.X);
        Grid.SetColumn(row.X, 0);
        grid.Children.Add(row.Y);
        Grid.SetColumn(row.Y, 1);
        grid.Children.Add(row.Width);
        Grid.SetColumn(row.Width, 2);
        grid.Children.Add(row.Height);
        Grid.SetColumn(row.Height, 3);

        var remove = new Button { Content = new FontIcon { Glyph = "\uE74D" } };
        ToolTipService.SetToolTip(remove, L("Zones_Remove"));
        remove.Click += (_, _) => _zoneList.Children.Remove(grid);
        grid.Children.Add(remove);
        Grid.SetColumn(remove, 4);

        _zoneList.Children.Add(grid);
    }

    private async Task SaveAsync()
    {
        if (_key is null)
        {
            return;
        }

        var zones = new List<NormalizedZone>();
        foreach (var grid in _zoneList.Children.OfType<Grid>())
        {
            if (grid.Tag is not ZoneRow row)
            {
                continue;
            }

            zones.Add(new NormalizedZone(
                row.Id,
                ToFraction(row.X.Value),
                ToFraction(row.Y.Value),
                ToFraction(row.Width.Value),
                ToFraction(row.Height.Value)));
        }

        await zoneStore.SetZonesAsync(_key, zones);
        _status.Text = L("Zones_Saved");
    }

    private static double ToFraction(double percent) => Math.Clamp(percent / 100.0, 0, 1);

    private static NumberBox NumberBox(double fraction) => new()
    {
        Minimum = 0,
        Maximum = 100,
        SmallChange = 1,
        LargeChange = 10,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        Value = Math.Round(fraction * 100),
        MinWidth = 90
    };

    private static TextBlock Header(string text, int column)
    {
        var block = new TextBlock { Text = text, Opacity = 0.75 };
        Grid.SetColumn(block, column);
        return block;
    }

    private string L(string key) => localization.GetString(SnapModule.ModuleId, key);

    private sealed record ZoneRow(string Id, NumberBox X, NumberBox Y, NumberBox Width, NumberBox Height);
}
