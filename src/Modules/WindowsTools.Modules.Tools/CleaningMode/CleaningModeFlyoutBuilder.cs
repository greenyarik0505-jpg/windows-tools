using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.CleaningMode;

/// <summary>
/// Builds the Cleaning Mode section UI for the Tools tray flyout.
/// </summary>
internal static class CleaningModeFlyoutBuilder
{
    public static UIElement Build(CleaningModeController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var durationCombo = new ComboBox
        {
            Header = localization.GetString(ToolsModule.ModuleId, "CleaningMode_Duration"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        durationCombo.Items.Add(localization.GetString(ToolsModule.ModuleId, "CleaningMode_30Sec"));
        durationCombo.Items.Add(localization.GetString(ToolsModule.ModuleId, "CleaningMode_1Min"));
        durationCombo.Items.Add(localization.GetString(ToolsModule.ModuleId, "CleaningMode_2Min"));
        durationCombo.SelectedIndex = 0;

        var hint = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "CleaningMode_UnlockHint"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75
        };

        var toggleButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        void RefreshButton()
        {
            toggleButton.Content = localization.GetString(
                ToolsModule.ModuleId,
                controller.IsActive ? "CleaningMode_Stop" : "CleaningMode_Start");
            durationCombo.IsEnabled = !controller.IsActive;
        }

        void OnStateChanged(object? sender, bool active) => RefreshButton();

        toggleButton.Click += (_, _) =>
        {
            if (controller.IsActive)
            {
                controller.Disable();
            }
            else
            {
                var duration = durationCombo.SelectedIndex switch
                {
                    1 => TimeSpan.FromMinutes(1),
                    2 => TimeSpan.FromMinutes(2),
                    _ => TimeSpan.FromSeconds(30)
                };
                controller.Enable(duration);
            }

            RefreshButton();
        };

        controller.StateChanged += OnStateChanged;
        container.Unloaded += (_, _) => controller.StateChanged -= OnStateChanged;

        RefreshButton();
        container.Children.Add(durationCombo);
        container.Children.Add(toggleButton);
        container.Children.Add(hint);
        return container;
    }
}
