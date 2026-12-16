using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WindowsTools.Modules.Island.Notifications;

/// <summary>Expanded Island card displaying active system notification details or access instructions.</summary>
internal sealed class NotificationExpandedView : StackPanel
{
    private readonly IslandNotificationService _service;
    private readonly TextBlock _headerText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
    private readonly TextBlock _bodyText = new() { FontSize = 11.5, MaxLines = 3, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255)) };
    private readonly Button _actionButton = new() { Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
    private readonly Button _muteAppButton = new() { Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
    private string? _activeAppToken;

    public NotificationExpandedView(IslandNotificationService service)
    {
        _service = service;
        Spacing = 6;
        _actionButton.Click += OnPrimaryClicked;
        _muteAppButton.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(_activeAppToken)) { _ = _service.ExcludeAppAsync(_activeAppToken); } };
        IslandAnimations.AttachTactileFeedback(_actionButton, hoverScale: 1.05f, pressScale: 0.93f);
        IslandAnimations.AttachTactileFeedback(_muteAppButton, hoverScale: 1.05f, pressScale: 0.93f);
        Children.Add(_headerText);
        Children.Add(_bodyText);
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _actionButton, _muteAppButton } });
        Loaded += (_, _) =>
        {
            _service.StateChanged += OnStateChanged;
            Refresh();
            IslandAnimations.FadeSlideStagger(Children, fromOffsetY: 6f);
        };
        Unloaded += (_, _) => _service.StateChanged -= OnStateChanged;
        Refresh();
    }

    public void Refresh()
    {
        if (!DispatcherQueue.HasThreadAccess) { _ = DispatcherQueue.TryEnqueue(Refresh); return; }

        var access = _service.AccessState;
        if (access != NotificationAccessState.Allowed)
        {
            _activeAppToken = null;
            _headerText.Text = access == NotificationAccessState.Denied
                ? IslandStrings.Get("Island_Notifications_DeniedShort", "Notifications blocked")
                : IslandStrings.Get("Island_Notifications_PromptShort", "Allow notifications");
            _bodyText.Text = access == NotificationAccessState.Denied
                ? IslandStrings.Get("Island_Notifications_DeniedHelp", "Open Windows Settings > Privacy & security > Notifications.")
                : IslandStrings.Get("Island_Notifications_PromptHelp", "Click to allow Windows notifications in Island.");
            _bodyText.Visibility = Visibility.Visible;
            _actionButton.Content = IslandStrings.Get("Island_Notifications_GrantAccess", "Grant permission");
            _actionButton.Visibility = access == NotificationAccessState.Unsupported ? Visibility.Collapsed : Visibility.Visible;
            _muteAppButton.Visibility = Visibility.Collapsed;
            return;
        }

        var current = _service.CurrentNotification;
        if (current is null)
        {
            _activeAppToken = null;
            _headerText.Text = IslandStrings.Get("Island_Notifications_Empty", "No new notifications");
            _bodyText.Visibility = Visibility.Collapsed;
            _actionButton.Visibility = Visibility.Collapsed;
            _muteAppButton.Visibility = Visibility.Collapsed;
            return;
        }

        _activeAppToken = current.AppName;
        _headerText.Text = $"{current.AppName} • {current.Title}";
        _bodyText.Text = current.Body;
        _bodyText.Visibility = string.IsNullOrWhiteSpace(current.Body) ? Visibility.Collapsed : Visibility.Visible;
        _actionButton.Content = IslandStrings.Get("Island_Notifications_Dismiss", "Dismiss");
        _actionButton.Visibility = Visibility.Visible;
        _muteAppButton.Content = $"{IslandStrings.Get("Island_Notifications_MuteAppPrefix", "Hide")} {current.AppName}";
        _muteAppButton.Visibility = Visibility.Visible;
    }

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();

    private async void OnPrimaryClicked(object sender, RoutedEventArgs e)
    {
        if (_service.AccessState == NotificationAccessState.Allowed) { _service.DismissCurrent(); return; }
        if (_service.AccessState == NotificationAccessState.Denied) { _ = await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")); return; }
        await _service.RequestAccessAsync();
    }
}

/// <summary>Settings panel configuring Island system notification filtering, DND respect, and permissions.</summary>
internal sealed class NotificationSettingsPanel : StackPanel
{
    public NotificationSettingsPanel(IslandNotificationService? service)
    {
        Spacing = 10;
        Children.Add(new TextBlock { Text = IslandStrings.Get("Island_Notifications_SettingsHeader", "System notifications in Island"), FontWeight = FontWeights.SemiBold });
        if (service is null)
        {
            Children.Add(new TextBlock { Text = IslandStrings.Get("Island_Notifications_PromptHelp", "Enable Island to configure notifications."), TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
            return;
        }

        var enabledToggle = new ToggleSwitch { Header = IslandStrings.Get("Island_Notifications_ShowToggle", "Show incoming Windows notifications"), IsOn = service.Settings.Enabled };
        var dndToggle = new ToggleSwitch { Header = IslandStrings.Get("Island_Notifications_DndToggle", "Respect Windows Do Not Disturb / Focus"), IsOn = service.Settings.RespectDoNotDisturb };
        var filterBox = new TextBox { Header = IslandStrings.Get("Island_Notifications_FilterHeader", "Exclude apps (comma-separated)"), PlaceholderText = "Teams, Slack, Outlook", Text = string.Join(", ", service.Settings.ExcludedApps) };
        var applyBtn = new Button { Content = IslandStrings.Get("Island_Notifications_ApplyFilter", "Save app filter") };

        Task SaveAsync() => service.UpdateSettingsAsync(enabledToggle.IsOn, dndToggle.IsOn, NotificationFilterEngine.ParseExcludedTokens(filterBox.Text));
        enabledToggle.Toggled += async (_, _) => await SaveAsync();
        dndToggle.Toggled += async (_, _) => await SaveAsync();
        applyBtn.Click += async (_, _) => await SaveAsync();

        var permText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        var permBtn = new Button { Content = IslandStrings.Get("Island_Notifications_GrantAccess", "Grant permission") };

        void UpdatePermissionUi()
        {
            var access = service.AccessState;
            permText.Text = access switch
            {
                NotificationAccessState.Allowed => IslandStrings.Get("Island_Notifications_StatusAllowed", "Windows notification access: Granted."),
                NotificationAccessState.Denied => IslandStrings.Get("Island_Notifications_DeniedHelp", "Open Windows Settings > Privacy & security > Notifications."),
                _ => IslandStrings.Get("Island_Notifications_PromptHelp", "Click to allow Windows notifications in Island.")
            };
            permBtn.Visibility = access is NotificationAccessState.Allowed or NotificationAccessState.Unsupported ? Visibility.Collapsed : Visibility.Visible;
        }

        permBtn.Click += async (_, _) =>
        {
            if (service.AccessState == NotificationAccessState.Denied) { _ = await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-notifications")); return; }
            await service.RequestAccessAsync();
            UpdatePermissionUi();
        };

        void OnChanged(object? sender, EventArgs e)
        {
            if (DispatcherQueue.HasThreadAccess) { UpdatePermissionUi(); }
            else { _ = DispatcherQueue.TryEnqueue(UpdatePermissionUi); }
        }

        service.StateChanged += OnChanged;
        Unloaded += (_, _) => service.StateChanged -= OnChanged;
        UpdatePermissionUi();

        Children.Add(enabledToggle);
        Children.Add(dndToggle);
        Children.Add(filterBox);
        Children.Add(applyBtn);
        Children.Add(permText);
        Children.Add(permBtn);
    }
}
