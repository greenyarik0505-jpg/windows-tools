using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowsTools.App.Styles;
using WindowsTools.Core.Modules;

namespace WindowsTools.App.Settings;

/// <summary>
/// "Modules" settings page: every module with its description, badges, an on/off switch and its own settings.
/// </summary>
public sealed partial class ModulesSettingsView : UserControl
{
    // Left inset of the settings expander, so its header lines up with the module name: padding + icon tile + spacing.
    private const double _settingsInset = 16 + 36 + 16;
    private const double _settingsEntranceOffset = -8;

    private IModuleManager? _moduleManager;
    private ILogger? _logger;
    private readonly HashSet<string> _busyModules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _failedModules = new(StringComparer.OrdinalIgnoreCase);
    private string? _justToggledModuleId;
    private string _searchQuery = string.Empty;
    private string _filterMode = "all";
    private bool _updatingFilterControls;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModulesSettingsView"/> class.
    /// </summary>
    public ModulesSettingsView()
    {
        InitializeComponent();
        Unloaded += (_, _) => Detach();
    }

    /// <summary>
    /// Gets the module cards currently shown, in display order (used for the staggered entrance).
    /// </summary>
    public IEnumerable<UIElement> Cards => ModuleList.Children;

    /// <summary>
    /// Connects the page to the module manager. Called once by the settings window.
    /// </summary>
    /// <param name="moduleManager">Manager that starts and stops modules.</param>
    /// <param name="logger">Logger for failures in module settings pages.</param>
    public void Initialize(IModuleManager moduleManager, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(moduleManager);
        ArgumentNullException.ThrowIfNull(logger);
        _moduleManager = moduleManager;
        _logger = logger;
        _moduleManager.ModuleStateChanged += OnModuleStateChanged;
        ApplyLocalizedStrings();
    }

    /// <summary>
    /// Stops listening to module changes. Called when the settings window closes.
    /// </summary>
    public void Detach()
    {
        if (_moduleManager is not null)
        {
            _moduleManager.ModuleStateChanged -= OnModuleStateChanged;
        }
    }

    /// <summary>
    /// Updates every visible text for the current language and rebuilds the list.
    /// </summary>
    public void ApplyLocalizedStrings()
    {
        HeaderText.Text = AppStrings.Get("Settings_Modules_Title", "Modules");
        IntroText.Text = AppStrings.Get("Settings_Modules_Intro", "Turn off what you don't use. A turned-off module uses no memory or CPU.");
        SearchBox.PlaceholderText = AppStrings.Get("Settings_Modules_SearchPlaceholder", "Search modules...");

        _updatingFilterControls = true;
        try
        {
            FilterAllItem.Content = AppStrings.Get("Settings_Modules_FilterAll", "All");
            FilterEnabledItem.Content = AppStrings.Get("Settings_Modules_FilterEnabled", "Enabled");
            FilterDisabledItem.Content = AppStrings.Get("Settings_Modules_FilterDisabled", "Disabled");
            FilterComboBox.SelectedIndex = _filterMode switch
            {
                "enabled" => 1,
                "disabled" => 2,
                _ => 0,
            };
        }
        finally
        {
            _updatingFilterControls = false;
        }

        Rebuild();
    }

    /// <summary>
    /// Rebuilds the module cards from the current module states.
    /// </summary>
    public void Rebuild()
    {
        if (_moduleManager is null)
        {
            return;
        }

        ModuleList.Children.Clear();
        var modules = _moduleManager.Modules;
        var enabledCount = modules.Count(static m => m.IsEnabled);
        var summaryFormat = AppStrings.Get("Settings_Modules_ActiveCountFormat", "{0} of {1} enabled");
        ActiveSummaryText.Text = modules.Count == 0
            ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, summaryFormat, enabledCount, modules.Count);

        var filteredCount = 0;
        foreach (var state in modules)
        {
            if (!MatchesFilter(state))
            {
                continue;
            }

            filteredCount++;
            ModuleList.Children.Add(CreateCard(state));
        }

        if (modules.Count == 0)
        {
            EmptyText.Text = AppStrings.Get("Settings_Modules_Empty", "No modules are installed.");
            EmptyText.Visibility = Visibility.Visible;
        }
        else if (filteredCount == 0)
        {
            EmptyText.Text = AppStrings.Get("Settings_Modules_NoMatches", "No modules match your search.");
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private bool MatchesFilter(ModuleRuntimeState state)
    {
        if (_filterMode == "enabled" && !state.IsEnabled)
        {
            return false;
        }

        if (_filterMode == "disabled" && state.IsEnabled)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_searchQuery))
        {
            return true;
        }

        var module = state.Module;
        var displayName = AppStrings.Get($"Module_{module.Id}_Name", module.Metadata.Name);
        var displayDescription = AppStrings.Get($"Module_{module.Id}_Description", module.Metadata.Description);
        return displayName.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
               || displayDescription.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
               || module.Id.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase);
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _searchQuery = sender.Text.Trim();
        Rebuild();
    }

    private void OnFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingFilterControls)
        {
            return;
        }

        _filterMode = (FilterComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        Rebuild();
    }

    private Border CreateCard(ModuleRuntimeState state)
    {
        var module = state.Module;
        var metadata = module.Metadata;
        var displayName = AppStrings.Get($"Module_{module.Id}_Name", metadata.Name);
        var displayDescription = AppStrings.Get($"Module_{module.Id}_Description", metadata.Description);

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new TextBlock { Text = displayName, Style = GetStyle("ModuleNameStyle") });
        if (metadata.IsExperimental)
        {
            header.Children.Add(CreateBadge(AppStrings.Get("Settings_Modules_Experimental", "Experimental"), "ExperimentalBadgeStyle"));
        }

        if (metadata.RequiresAdmin)
        {
            header.Children.Add(CreateBadge(AppStrings.Get("Settings_Modules_RequiresAdmin", "Needs administrator rights"), "AdminBadgeStyle"));
        }

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(header);
        text.Children.Add(new TextBlock { Text = displayDescription, Style = GetStyle("ModuleDescriptionStyle") });

        var error = _failedModules.TryGetValue(module.Id, out var failure) ? failure : null;
        if (error is not null)
        {
            text.Children.Add(new TextBlock { Text = error, Style = GetStyle("ModuleErrorStyle") });
        }

        var isBusy = _busyModules.Contains(module.Id);
        var toggle = new ToggleSwitch
        {
            IsOn = state.IsEnabled,
            IsEnabled = !isBusy,
            OnContent = AppStrings.Get("Settings_Toggle_On", "On"),
            OffContent = AppStrings.Get("Settings_Toggle_Off", "Off"),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = module.Id,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, displayName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(toggle, "ModuleToggle_" + module.Id);

        // Attach after setting IsOn so building the card does not start or stop the module.
        toggle.Toggled += OnModuleToggled;

        // Shown while the module starts or stops, so a slow module does not look like a frozen switch.
        var progress = new ProgressRing
        {
            Width = 20,
            Height = 20,
            IsActive = isBusy,
            Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var switchPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        switchPanel.Children.Add(progress);
        switchPanel.Children.Add(toggle);

        var isOn = state.IsRunning;
        var iconTile = new Border
        {
            Style = GetStyle(isOn ? "ModuleIconTileOnStyle" : "ModuleIconTileOffStyle"),
            Child = new FontIcon
            {
                Glyph = string.IsNullOrEmpty(metadata.IconGlyph) ? "\uEA86" : metadata.IconGlyph,
                Style = GetStyle(isOn ? "ModuleIconOnStyle" : "ModuleIconOffStyle"),
            },
        };

        var row = new Grid { Style = GetStyle("ModuleCardRowStyle") };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(iconTile);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        Grid.SetColumn(switchPanel, 2);
        row.Children.Add(switchPanel);

        var body = new StackPanel();
        body.Children.Add(row);

        if (state.IsRunning && module is IModuleSettingsProvider provider)
        {
            var expander = CreateModuleSettingsExpander(module.Id, provider);
            body.Children.Add(expander);

            // The module was just switched on: let its settings row arrive instead of popping in.
            if (string.Equals(_justToggledModuleId, module.Id, StringComparison.OrdinalIgnoreCase))
            {
                Motion.PlayEntrance(expander, _settingsEntranceOffset);
            }
        }

        return new Border { Style = GetStyle("ModuleCardStyle"), Child = body };
    }

    private Expander CreateModuleSettingsExpander(string moduleId, IModuleSettingsProvider provider)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new FontIcon { Glyph = "\uE713", Style = GetStyle("ModuleSettingsHeaderIconStyle") });
        header.Children.Add(new TextBlock { Text = AppStrings.Get("Settings_Modules_ModuleSettings", "Module settings"), VerticalAlignment = VerticalAlignment.Center });

        var expander = new Expander
        {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(0, 0, 8, 8),
        };

        // Lightweight styling scoped to this expander: it becomes the lower part of the card (a divider line and
        // a quiet header aligned with the module name) instead of a second card nested inside the first one.
        // Only theme-independent values here; the divider keeps the theme-aware default brush.
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        expander.Resources["ExpanderHeaderBackground"] = transparent;
        expander.Resources["ExpanderContentBackground"] = transparent;
        expander.Resources["ExpanderHeaderBorderThickness"] = new Thickness(0, 1, 0, 0);
        expander.Resources["ExpanderContentDownBorderThickness"] = new Thickness(0, 1, 0, 0);
        expander.Resources["ExpanderHeaderPadding"] = new Thickness(_settingsInset, 0, 0, 0);
        expander.Resources["ExpanderContentPadding"] = new Thickness(_settingsInset, 16, 16, 16);

        // Created on first expand: a module's settings UI may be heavy, and most users never open it.
        expander.Expanding += (sender, _) =>
        {
            if (sender.Content is not null)
            {
                return;
            }

            try
            {
                sender.Content = provider.CreateSettingsContent() as UIElement ?? CreateMessage(
                    AppStrings.Get("Settings_Modules_SettingsFailed", "This module's settings could not be shown. Details are in the log."));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // One broken module page must not take down the whole settings window.
                if (_logger is not null)
                {
                    SettingsLog.ModuleSettingsFailed(_logger, moduleId, ex);
                }

                sender.Content = CreateMessage(
                    AppStrings.Get("Settings_Modules_SettingsFailed", "This module's settings could not be shown. Details are in the log."));
            }
        };

        return expander;
    }

    private Style GetStyle(string key) => (Style)Resources[key];

    private TextBlock CreateMessage(string text) => new() { Text = text, Style = GetStyle("ModuleMessageStyle") };

    private Border CreateBadge(string text, string styleKey) => new()
    {
        Style = GetStyle(styleKey),
        Child = new TextBlock { Text = text, Style = GetStyle("ModuleBadgeTextStyle") },
    };

    private async void OnModuleToggled(object sender, RoutedEventArgs e)
    {
        if (_moduleManager is null || sender is not ToggleSwitch { Tag: string moduleId } toggle)
        {
            return;
        }

        _busyModules.Add(moduleId);
        _failedModules.Remove(moduleId);
        toggle.IsEnabled = false;
        if (toggle.Parent is StackPanel { Children: [ProgressRing progress, ..] })
        {
            progress.Visibility = Visibility.Visible;
            progress.IsActive = true;
        }
        try
        {
            if (toggle.IsOn)
            {
                var running = await _moduleManager.EnableModuleAsync(moduleId);
                if (!running)
                {
                    var reason = _moduleManager.Modules.FirstOrDefault(m => string.Equals(m.Module.Id, moduleId, StringComparison.OrdinalIgnoreCase))?.LastError;
                    _failedModules[moduleId] = AppStrings.Get("Settings_Modules_StartFailed", "Couldn't turn the module on. Details are in the log.")
                        + (string.IsNullOrWhiteSpace(reason) ? string.Empty : " (" + reason + ")");
                }
            }
            else
            {
                await _moduleManager.DisableModuleAsync(moduleId);
            }
        }
        finally
        {
            _busyModules.Remove(moduleId);
            _justToggledModuleId = moduleId;
            Rebuild();
            _justToggledModuleId = null;
        }
    }

    private void OnModuleStateChanged(object? sender, ModuleStateChangedEventArgs e)
    {
        // Raised from background threads; the cards belong to the UI thread.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_busyModules.Count == 0)
            {
                Rebuild();
            }
        });
    }
}
