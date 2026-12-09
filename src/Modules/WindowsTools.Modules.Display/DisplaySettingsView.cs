using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Display;

/// <summary>
/// Builds the Display module settings shown under its card in the settings window.
/// </summary>
internal static class DisplaySettingsView
{
    public static StackPanel Build(
        ILocalizationService localization,
        IBluetoothRadioInterop bluetoothRadio,
        bool turnOffBluetoothDuringSleep,
        Func<bool, Task> setTurnOffBluetoothDuringSleepAsync,
        CancellationToken lifetime)
    {
        var panel = new StackPanel { Spacing = 8 };

        var toggle = new ToggleSwitch
        {
            Header = localization.GetString(DisplayModule.ModuleId, "Bluetooth_Sleep_Toggle"),
            IsOn = turnOffBluetoothDuringSleep,
        };
        AutomationProperties.SetAutomationId(toggle, "DisplayBluetoothSleepToggle");
        toggle.Toggled += async (_, _) => await setTurnOffBluetoothDuringSleepAsync(toggle.IsOn);

        var description = new TextBlock
        {
            Text = localization.GetString(DisplayModule.ModuleId, "Bluetooth_Sleep_Description"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
        };

        var noRadio = new TextBlock
        {
            Text = localization.GetString(DisplayModule.ModuleId, "Bluetooth_NoRadio"),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        panel.Children.Add(toggle);
        panel.Children.Add(description);
        panel.Children.Add(noRadio);

        panel.Loaded += async (_, _) =>
        {
            bool? isOn;
            try
            {
                isOn = await bluetoothRadio.GetIsOnAsync(lifetime);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // If the radio cannot be read, leave the switch usable; the sleep handler degrades on its own.
                return;
            }

            if (isOn is null && !toggle.IsOn)
            {
                toggle.IsEnabled = false;
                noRadio.Visibility = Visibility.Visible;
            }
        };

        return panel;
    }
}
