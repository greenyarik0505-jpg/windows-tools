using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using WindowsTools.Core.Localization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Builds the Color Picker tray flyout section.
/// </summary>
internal static class ColorPickerFlyoutBuilder
{
    public static UIElement Build(
        ColorPickerController controller,
        IScreenColorSamplerInterop screenSampler,
        ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var picker = new Microsoft.UI.Xaml.Controls.ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false
        };

        var pickScreenBtn = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "ColorPicker_PickScreen"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var hexBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        var rgbBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        var hslBtn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };

        var historyPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4
        };

        void ApplyColor(Color color)
        {
            var sample = new ColorSample(color.R, color.G, color.B);
            UpdateReadouts(sample);
            controller.RecordPick(sample);
            RefreshHistory();
        }

        void UpdateReadouts(ColorSample sample)
        {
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
                    picker.Color = Color.FromArgb(255, sample.R, sample.G, sample.B);
                    UpdateReadouts(sample);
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

            try
            {
                var pkg = new DataPackage();
                pkg.SetText(text);
                Clipboard.SetContent(pkg);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                return;
            }

            var c = picker.Color;
            controller.RecordPick(new ColorSample(c.R, c.G, c.B));
            RefreshHistory();
        }

        pickScreenBtn.Click += async (_, _) =>
        {
            var completion = new TaskCompletionSource<ColorSample?>();
            var overlay = new ColorPickerScreenPickOverlay(screenSampler, localization, completion);
            overlay.Activate();
            var picked = await completion.Task.ConfigureAwait(true);
            if (picked is null)
            {
                return;
            }

            picker.Color = Color.FromArgb(255, picked.R, picked.G, picked.B);
            ApplyColor(picker.Color);
        };

        picker.ColorChanged += (_, args) => UpdateReadouts(new ColorSample(args.NewColor.R, args.NewColor.G, args.NewColor.B));
        hexBtn.Click += (_, _) => CopyText(hexBtn.Content?.ToString());
        rgbBtn.Click += (_, _) => CopyText(rgbBtn.Content?.ToString());
        hslBtn.Click += (_, _) => CopyText(hslBtn.Content?.ToString());

        UpdateReadouts(new ColorSample(picker.Color.R, picker.Color.G, picker.Color.B));
        RefreshHistory();

        container.Children.Add(pickScreenBtn);
        container.Children.Add(picker);
        container.Children.Add(hexBtn);
        container.Children.Add(rgbBtn);
        container.Children.Add(hslBtn);
        container.Children.Add(historyPanel);
        return container;
    }
}
