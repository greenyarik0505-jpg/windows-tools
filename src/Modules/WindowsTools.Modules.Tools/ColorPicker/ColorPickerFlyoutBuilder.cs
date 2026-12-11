using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Builds the Color Picker section UI for the Tools tray flyout.
/// </summary>
internal static class ColorPickerFlyoutBuilder
{
    public static UIElement Build(ColorPickerController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "ColorPicker_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var picker = new Microsoft.UI.Xaml.Controls.ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false
        };

        var hexBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        var rgbBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        var hslBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };

        var historyPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };

        void UpdateReadouts(Color color)
        {
            var sample = new ColorSample(color.R, color.G, color.B);
            hexBtn.Content = sample.ToHex();
            rgbBtn.Content = sample.ToRgb();
            hslBtn.Content = sample.ToHsl();
        }

        void RefreshHistory()
        {
            historyPanel.Children.Clear();
            foreach (var sample in controller.History)
            {
                var swatch = new Button
                {
                    Width = 24,
                    Height = 24,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Color.FromArgb(255, sample.R, sample.G, sample.B))
                };
                swatch.Click += (_, _) =>
                {
                    var c = Color.FromArgb(255, sample.R, sample.G, sample.B);
                    picker.Color = c;
                    UpdateReadouts(c);
                };
                historyPanel.Children.Add(swatch);
            }
        }

        void CopyText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);

            var c = picker.Color;
            controller.RecordPick(new ColorSample(c.R, c.G, c.B));
            RefreshHistory();
        }

        picker.ColorChanged += (_, args) => UpdateReadouts(args.NewColor);
        hexBtn.Click += (_, _) => CopyText(hexBtn.Content?.ToString());
        rgbBtn.Click += (_, _) => CopyText(rgbBtn.Content?.ToString());
        hslBtn.Click += (_, _) => CopyText(hslBtn.Content?.ToString());

        UpdateReadouts(picker.Color);
        RefreshHistory();

        container.Children.Add(header);
        container.Children.Add(picker);
        container.Children.Add(hexBtn);
        container.Children.Add(rgbBtn);
        container.Children.Add(hslBtn);
        container.Children.Add(historyPanel);
        return container;
    }
}
