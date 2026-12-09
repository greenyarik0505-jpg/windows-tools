using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Modules.Agents.ClaudeCode;
using WindowsTools.Modules.Agents.Notifications;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// Settings for the Agents module: turning Claude Code hooks on and off, and which toasts to show. Installing hooks
/// always shows the exact JSON that will be added first and waits for the user to confirm.
/// </summary>
internal sealed partial class AgentsSettingsView : StackPanel
{
    private readonly ClaudeHookInstaller _installer;
    private readonly AgentsModule _module;
    private readonly ILogger _logger;
    private readonly ToggleSwitch _notifyNeedsYou = new();
    private readonly ToggleSwitch _notifyFinished = new();
    private readonly NumberBox _finishedAfter = new() { Minimum = 0, Maximum = 3600, SmallChange = 10, LargeChange = 60, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ToggleSwitch _notifyLimits = new();
    private AgentNotificationSettings? _notificationSettings;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _setUp = new();
    private readonly Button _remove = new();
    private readonly StackPanel _review = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    public AgentsSettingsView(ClaudeHookInstaller installer, AgentsModule module, ILogger logger)
    {
        _installer = installer;
        _module = module;
        _logger = logger;
        Spacing = 12;

        _setUp.Content = AgentStrings.Get("Hooks_SetUp", "Turn on instant status…");
        _setUp.Click += (_, _) => ShowReview();
        AutomationProperties.SetAutomationId(_setUp, "AgentsHooksSetUp");

        _remove.Content = AgentStrings.Get("Hooks_Remove", "Remove hooks");
        _remove.Click += async (_, _) => await RunAsync(_installer.Uninstall);
        AutomationProperties.SetAutomationId(_remove, "AgentsHooksRemove");

        Children.Add(_status);
        Children.Add(_setUp);
        Children.Add(_remove);
        Children.Add(_review);
        Children.Add(_error);
        Refresh();
        AddNotificationSection();
    }

    private void AddNotificationSection()
    {
        Children.Add(new TextBlock
        {
            Text = AgentStrings.Get("Notify_Header", "Notifications"),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            Margin = new Thickness(0, 12, 0, 0),
        });
        Children.Add(new TextBlock
        {
            Text = AgentStrings.Get("Notify_Explain", "Toasts show only the session name, the agent and its state, never your prompts or code."),
            TextWrapping = TextWrapping.Wrap,
        });

        Setup(_notifyNeedsYou, "Notify_NeedsYouToggle", "When a session needs you", "AgentsNotifyNeedsYou", (s, on) => s.NeedsYou = on);
        Setup(_notifyFinished, "Notify_FinishedToggle", "When a long turn finishes", "AgentsNotifyFinished", (s, on) => s.TurnFinished = on);
        Setup(_notifyLimits, "Notify_LimitsToggle", "When a plan limit reaches 80 % or 95 %", "AgentsNotifyLimits", (s, on) => s.PlanLimits = on);

        _finishedAfter.Header = AgentStrings.Get("Notify_FinishedAfter", "Only turns longer than (seconds)");
        _finishedAfter.IsEnabled = false;
        _finishedAfter.ValueChanged += (_, args) =>
        {
            if (!double.IsNaN(args.NewValue))
            {
                Change(s => s.FinishedAfterSeconds = (int)Math.Round(args.NewValue));
            }
        };
        AutomationProperties.SetAutomationId(_finishedAfter, "AgentsNotifyFinishedAfter");

        Children.Add(_notifyNeedsYou);
        Children.Add(_notifyFinished);
        Children.Add(_finishedAfter);
        Children.Add(_notifyLimits);
        _ = LoadNotificationSettingsAsync();
    }

    private void Setup(ToggleSwitch toggle, string key, string fallback, string automationId, Action<AgentNotificationSettings, bool> apply)
    {
        toggle.Header = AgentStrings.Get(key, fallback);
        toggle.IsEnabled = false;
        toggle.Toggled += (_, _) => Change(s => apply(s, toggle.IsOn));
        AutomationProperties.SetAutomationId(toggle, automationId);
    }

    private async Task LoadNotificationSettingsAsync()
    {
        AgentNotificationSettings settings;
        try
        {
            settings = await _module.LoadNotificationSettingsAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AgentsLog.NotificationSettingsFailed(_logger, ex);
            settings = new AgentNotificationSettings();
        }

        _notifyNeedsYou.IsOn = settings.NeedsYou;
        _notifyFinished.IsOn = settings.TurnFinished;
        _finishedAfter.Value = settings.FinishedAfterSeconds;
        _notifyLimits.IsOn = settings.PlanLimits;

        // Assigned last, so setting the initial values above does not save them back.
        _notificationSettings = settings;
        _notifyNeedsYou.IsEnabled = _notifyFinished.IsEnabled = _finishedAfter.IsEnabled = _notifyLimits.IsEnabled = true;
    }

    private async void Change(Action<AgentNotificationSettings> apply)
    {
        if (_notificationSettings is null)
        {
            return;
        }

        apply(_notificationSettings);
        try
        {
            await _module.SaveNotificationSettingsAsync(_notificationSettings.Clone());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AgentsLog.NotificationSettingsFailed(_logger, ex);
        }
    }

    private void ShowReview()
    {
        _review.Children.Clear();
        _review.Children.Add(new TextBlock
        {
            Text = AgentStrings.Get(
                "Hooks_Explain",
                "WindowsTools will add these hooks to your Claude Code settings. Nothing else in the file changes, and a backup is kept next to it. The hooks send only the session id, event name and tool name, never your prompts or code."),
            TextWrapping = TextWrapping.Wrap,
        });
        _review.Children.Add(new TextBlock
        {
            Text = AgentStrings.Get("Hooks_File", "File: {0}").Replace("{0}", _installer.SettingsPath, StringComparison.Ordinal),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });

        // A read-only TextBox does not grow with multi-line text, so show the JSON as selectable text in a scroller.
        var previewText = new TextBlock
        {
            Text = _installer.DescribeAddition(),
            IsTextSelectionEnabled = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
        };
        AutomationProperties.SetAutomationId(previewText, "AgentsHooksPreview");
        _review.Children.Add(new ScrollViewer
        {
            Content = previewText,
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        var confirm = new Button
        {
            Content = AgentStrings.Get("Hooks_Install", "Add hooks"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        confirm.Click += async (_, _) => await RunAsync(_installer.Install);
        AutomationProperties.SetAutomationId(confirm, "AgentsHooksConfirm");

        var cancel = new Button { Content = AgentStrings.Get("Hooks_Cancel", "Cancel") };
        cancel.Click += (_, _) => Refresh();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        _review.Children.Add(buttons);

        _review.Visibility = Visibility.Visible;
        _setUp.Visibility = Visibility.Collapsed;
    }

    private async Task RunAsync(Action change)
    {
        IsHitTestVisible = false;
        string? error = null;
        try
        {
            // File work off the UI thread: the file is small, but OneDrive or antivirus can make the disk slow.
            await Task.Run(change);
        }
        catch (InvalidDataException ex)
        {
            AgentsLog.HooksChangeFailed(_logger, ex);
            error = AgentStrings.Get("Hooks_InvalidSettings", "Claude Code settings.json is not valid JSON, so it was left untouched.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AgentsLog.HooksChangeFailed(_logger, ex);
            error = AgentStrings.Get("Hooks_Error", "Couldn't change Claude Code settings: {0}").Replace("{0}", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            IsHitTestVisible = true;
        }

        Refresh();
        _error.Text = error ?? string.Empty;
        _error.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh()
    {
        bool installed;
        try
        {
            installed = _installer.IsInstalled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AgentsLog.HooksChangeFailed(_logger, ex);
            installed = false;
        }

        _status.Text = installed
            ? AgentStrings.Get("Hooks_StatusOn", "Instant status is on: Claude Code tells WindowsTools right away when it needs you or finishes a turn.")
            : AgentStrings.Get("Hooks_StatusOff", "Instant status is off. \"Needs you\" is detected from Claude Code logs, which can take a while.");
        _setUp.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        _remove.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        _review.Visibility = Visibility.Collapsed;
        _review.Children.Clear();
    }
}
