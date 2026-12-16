using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsTools.Modules.Island.Downloads;

/// <summary>Expanded Island card displaying tracked downloads with Open, Explorer, and Dismiss actions.</summary>
internal sealed class DownloadsExpandedView : StackPanel
{
    private readonly DownloadsWatcherService _service;
    private readonly StackPanel _rowsPanel = new() { Spacing = 6 };

    public DownloadsExpandedView(DownloadsWatcherService service)
    {
        _service = service;
        Spacing = 6;
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(new ScrollViewer { MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rowsPanel });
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
        foreach (var item in _service.GetItems())
        {
            var container = new StackPanel { Spacing = 3 };
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.FileName, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = FormatStatus(item), FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(text);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            if (item.Stage == DownloadItemStage.Completed)
            {
                var path = item.FilePath;
                actions.Children.Add(MakeBtn(subtle, IslandStrings.Get("Island_Downloads_Open", "Open"), null, () => DownloadsWatcherService.TryOpenFile(path), 8));
                actions.Children.Add(MakeBtn(subtle, new FontIcon { Glyph = "\uE838", FontSize = 12 }, IslandStrings.Get("Island_Downloads_RevealTooltip", "Show in Explorer"), () => DownloadsWatcherService.TryRevealInExplorer(path), 6));
            }

            var id = item.Id;
            actions.Children.Add(MakeBtn(subtle, new FontIcon { Glyph = "\uE711", FontSize = 12 }, IslandStrings.Get("Island_Downloads_DismissTooltip", "Dismiss"), () => _service.Dismiss(id), 6));
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            container.Children.Add(row);

            if (item.Stage == DownloadItemStage.InProgress)
            {
                container.Children.Add(new ProgressBar { IsIndeterminate = item.Progress is null, Minimum = 0, Maximum = 1, Value = item.Progress ?? 0 });
            }

            _rowsPanel.Children.Add(container);
        }

        if (IsLoaded && _rowsPanel.Children.Count > 0)
        {
            IslandAnimations.FadeSlideStagger(_rowsPanel.Children, fromOffsetY: 6f);
        }
    }

    private static Button MakeBtn(Style? style, object content, string? tooltip, Action onClick, double hPad)
    {
        var btn = new Button { Style = style, Padding = new Thickness(hPad, 3, hPad, 3), Content = content };
        if (tooltip is not null) { ToolTipService.SetToolTip(btn, tooltip); }
        btn.Click += (_, _) => onClick();
        IslandAnimations.AttachTactileFeedback(btn, hoverScale: 1.06f, pressScale: 0.92f);
        return btn;
    }

    private static string FormatStatus(TrackedDownloadItem item)
    {
        var size = DownloadFileClassifier.FormatByteSize(item.BytesReceived);
        if (item.Stage != DownloadItemStage.InProgress)
        {
            var ready = IslandStrings.Get("Island_Downloads_Ready", "Downloaded");
            return item.BytesReceived > 0 ? $"{ready} · {size}" : ready;
        }

        if (item.BytesPerSecond >= 1.0) { return $"{size} · {DownloadFileClassifier.FormatByteSize((long)item.BytesPerSecond)}/s"; }
        var label = IslandStrings.Get("Island_Downloads_Downloading", "Downloading...");
        return item.BytesReceived > 0 ? $"{label} ({size})" : label;
    }
}
