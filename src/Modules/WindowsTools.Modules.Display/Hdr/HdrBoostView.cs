using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Hdr;

/// <summary>
/// Builds the HDR part of the Display flyout: HDR state and SDR white level per display, and the extra brightness
/// switch, which is shown only when HDR is on for every display.
/// </summary>
internal static class HdrBoostView
{
    public static StackPanel Build(HdrBoostController boost, ILocalizationService localization, CancellationToken lifetime)
    {
        // Hidden until we know at least one display can do HDR, so SDR-only PCs see nothing new.
        var root = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        var populated = false;
        EventHandler? stoppedHandler = null;

        root.Loaded += async (_, _) =>
        {
            if (populated)
            {
                return;
            }

            populated = true;
            HdrAvailability availability;
            try
            {
                availability = await Task.Run(boost.GetAvailability, lifetime);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            stoppedHandler = Populate(root, availability, boost, localization, lifetime);
            if (stoppedHandler is not null)
            {
                boost.AutomaticallyStopped += stoppedHandler;
            }
        };

        root.Unloaded += (_, _) =>
        {
            if (stoppedHandler is not null)
            {
                boost.AutomaticallyStopped -= stoppedHandler;
                stoppedHandler = null;
            }

            populated = false;
            root.Children.Clear();
        };

        return root;
    }

    private static EventHandler? Populate(
        StackPanel root,
        HdrAvailability availability,
        HdrBoostController boost,
        ILocalizationService localization,
        CancellationToken lifetime)
    {
        root.Children.Clear();
        if (!availability.Displays.Any(d => d.IsHdrSupported))
        {
            root.Visibility = Visibility.Collapsed;
            return null;
        }

        root.Visibility = Visibility.Visible;
        root.Children.Add(new TextBlock
        {
            Text = Text(localization, "Hdr_Title"),
            FontWeight = FontWeights.SemiBold,
        });

        for (var i = 0; i < availability.Displays.Count; i++)
        {
            root.Children.Add(Caption(DescribeDisplay(availability.Displays[i], i, localization)));
        }

        if (!availability.CanBoost)
        {
            boost.Stop();
            root.Children.Add(Caption(Text(localization, "Hdr_Boost_NeedsHdr")));
            return null;
        }

        var toggle = new ToggleSwitch
        {
            Header = Text(localization, "Hdr_Boost_Toggle"),
            IsOn = boost.IsActive,
        };
        AutomationProperties.SetAutomationId(toggle, "DisplayHdrBoostToggle");

        var level = new Slider
        {
            Header = Text(localization, "Hdr_Boost_Level"),
            Minimum = HdrBoostController.MinimumPercent,
            Maximum = HdrBoostController.MaximumPercent,
            StepFrequency = 5,
            Value = boost.Percent,
            IsEnabled = boost.IsActive,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(level, Text(localization, "Hdr_Boost_Level"));
        AutomationProperties.SetAutomationId(level, "DisplayHdrBoostLevel");

        var status = Caption(string.Empty);
        status.Visibility = Visibility.Collapsed;

        void ShowStatus(string key)
        {
            status.Text = Text(localization, key);
            status.Visibility = Visibility.Visible;
        }

        var reverting = false;
        void SetToggleQuietly(bool isOn)
        {
            reverting = true;
            toggle.IsOn = isOn;
            reverting = false;
            level.IsEnabled = isOn;
        }

        toggle.Toggled += async (_, _) =>
        {
            if (reverting)
            {
                return;
            }

            status.Visibility = Visibility.Collapsed;
            if (!toggle.IsOn)
            {
                boost.Stop();
                level.IsEnabled = false;
                return;
            }

            var percent = (int)Math.Round(level.Value);
            bool started;
            try
            {
                // Reads the display configuration first; keep that off the UI thread.
                started = await Task.Run(() => boost.TryStart(percent), lifetime);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            SetToggleQuietly(started);
            if (!started)
            {
                ShowStatus("Hdr_Boost_Failed");
            }
        };

        level.ValueChanged += (_, e) =>
        {
            if (!boost.TrySetPercent((int)Math.Round(e.NewValue)))
            {
                SetToggleQuietly(false);
                ShowStatus("Hdr_Boost_Failed");
            }
        };

        root.Children.Add(toggle);
        root.Children.Add(level);
        root.Children.Add(Caption(Text(localization, "Hdr_Boost_Description")));
        root.Children.Add(status);

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        return (_, _) => dispatcher.TryEnqueue(() =>
        {
            SetToggleQuietly(false);
            ShowStatus("Hdr_Boost_AutoStopped");
        });
    }

    private static string DescribeDisplay(HdrDisplayStatus display, int index, ILocalizationService localization)
    {
        var name = string.IsNullOrWhiteSpace(display.FriendlyName)
            ? localization.GetString(DisplayModule.ModuleId, "Monitor_Generic", index + 1)
            : display.FriendlyName;

        if (!display.IsHdrActive)
        {
            return localization.GetString(DisplayModule.ModuleId, "Hdr_DisplayOff", name);
        }

        return display.SdrWhiteLevelNits is { } nits
            ? localization.GetString(
                DisplayModule.ModuleId,
                "Hdr_DisplayOn",
                name,
                Math.Round(nits).ToString(CultureInfo.CurrentCulture))
            : localization.GetString(DisplayModule.ModuleId, "Hdr_DisplayOnNoLevel", name);
    }

    private static string Text(ILocalizationService localization, string key) =>
        localization.GetString(DisplayModule.ModuleId, key);

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.75,
        FontSize = 12,
    };
}
