using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Modules.Display.Brightness;
using WindowsTools.Modules.Display.Hdr;

namespace WindowsTools.Modules.Display;

/// <summary>
/// Builds the tray flyout section: one brightness slider and, where supported, a power switch per monitor, followed
/// by the HDR extra brightness controls.
/// </summary>
internal static partial class DisplayFlyoutView
{
    public static StackPanel Build(
        MonitorBrightnessService brightness,
        HdrBoostController hdrBoost,
        ILocalizationService localization,
        ILogger logger,
        CancellationToken lifetime)
    {
        // The monitor list replaces its own children once loaded, so the HDR part lives next to it, not inside it.
        var section = new StackPanel { Spacing = 12 };
        var root = new StackPanel { Spacing = 12 };
        section.Children.Add(root);
        section.Children.Add(HdrBoostView.Build(hdrBoost, localization, lifetime));
        root.Children.Add(Caption(localization.GetString(DisplayModule.ModuleId, "Flyout_Loading")));

        var loaded = false;
        root.Loaded += async (_, _) =>
        {
            // The flyout can re-add the same element; read the monitors only once per build.
            if (loaded)
            {
                return;
            }

            loaded = true;
            await PopulateAsync(root, brightness, localization, logger, lifetime);
        };

        return section;
    }

    private static async Task PopulateAsync(
        StackPanel root,
        MonitorBrightnessService brightness,
        ILocalizationService localization,
        ILogger logger,
        CancellationToken lifetime)
    {
        IReadOnlyList<MonitorBrightnessState> monitors;
        try
        {
            // Runs on the thread pool; the continuation returns to the UI thread.
            monitors = await brightness.GetMonitorsAsync(lifetime);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogReadFailed(logger, ex);
            root.Children.Clear();
            root.Children.Add(Caption(localization.GetString(DisplayModule.ModuleId, "Flyout_Error")));
            return;
        }

        root.Children.Clear();
        if (monitors.Count == 0)
        {
            root.Children.Add(Caption(localization.GetString(DisplayModule.ModuleId, "Flyout_NoMonitors")));
            return;
        }

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        for (var i = 0; i < monitors.Count; i++)
        {
            root.Children.Add(BuildMonitor(monitors[i], i, monitors.Count, brightness, localization, dispatcher, lifetime));
        }
    }

    private static StackPanel BuildMonitor(
        MonitorBrightnessState state,
        int index,
        int monitorCount,
        MonitorBrightnessService brightness,
        ILocalizationService localization,
        DispatcherQueue dispatcher,
        CancellationToken lifetime)
    {
        var name = DisplayName(state, index, localization);
        var panel = new StackPanel { Spacing = 4 };
        var error = Caption(localization.GetString(DisplayModule.ModuleId, "Monitor_ChangeFailed"));
        error.Visibility = Visibility.Collapsed;

        void ShowError() => dispatcher.TryEnqueue(() => error.Visibility = Visibility.Visible);

        if (state.IsControllable)
        {
            var slider = new Slider
            {
                Header = name,
                Minimum = 0,
                Maximum = 100,
                StepFrequency = 1,
                Value = state.BrightnessPercent ?? 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(slider, name);
            AutomationProperties.SetAutomationId(slider, "DisplayBrightness_" + index);

            var sender = new LatestValueSender(async percent =>
            {
                if (!await brightness.SetBrightnessAsync(state, percent, lifetime).ConfigureAwait(false))
                {
                    ShowError();
                }
            });
            slider.ValueChanged += (_, e) => sender.Post((int)Math.Round(e.NewValue));
            panel.Children.Add(slider);
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = name });
            panel.Children.Add(Caption(localization.GetString(DisplayModule.ModuleId, "Monitor_Unsupported")));
        }

        if (state.SupportsPower)
        {
            panel.Children.Add(BuildPowerSwitch(state, index, monitorCount, brightness, localization, ShowError, lifetime));
        }

        panel.Children.Add(error);
        return panel;
    }

    private static ToggleSwitch BuildPowerSwitch(
        MonitorBrightnessState state,
        int index,
        int monitorCount,
        MonitorBrightnessService brightness,
        ILocalizationService localization,
        Action showError,
        CancellationToken lifetime)
    {
        var power = new ToggleSwitch
        {
            Header = localization.GetString(DisplayModule.ModuleId, "Monitor_Power"),
            IsOn = state.IsPoweredOn,
        };
        AutomationProperties.SetAutomationId(power, "DisplayPower_" + index);

        // Turning off the only screen would also hide this switch, leaving no way back except the power button.
        if (monitorCount < 2)
        {
            power.IsEnabled = false;
            ToolTipService.SetToolTip(power, localization.GetString(DisplayModule.ModuleId, "Monitor_Power_OnlyScreen"));
        }

        var reverting = false;
        power.Toggled += async (_, _) =>
        {
            if (reverting)
            {
                return;
            }

            var requested = power.IsOn;
            bool accepted;
            try
            {
                accepted = await brightness.SetPowerAsync(state, requested, lifetime);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!accepted)
            {
                reverting = true;
                power.IsOn = !requested;
                reverting = false;
                showError();
            }
        };

        return power;
    }

    private static string DisplayName(MonitorBrightnessState state, int index, ILocalizationService localization)
    {
        if (!string.IsNullOrWhiteSpace(state.Device.FriendlyName))
        {
            return state.Device.FriendlyName;
        }

        return state.Device.IsInternal
            ? localization.GetString(DisplayModule.ModuleId, "Monitor_BuiltIn")
            : localization.GetString(DisplayModule.ModuleId, "Monitor_Generic", index + 1);
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.75,
        FontSize = 12,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the monitor list.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}
