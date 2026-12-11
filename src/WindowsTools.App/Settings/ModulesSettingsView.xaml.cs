using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Modules;

namespace WindowsTools.App.Settings;

/// <summary>
/// "Modules" settings page: every module with its description, badges, an on/off switch and its own settings.
/// </summary>
public sealed partial class ModulesSettingsView : UserControl
{
    private IModuleManager? _moduleManager;
    private ILogger? _logger;
    private readonly HashSet<string> _busyModules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _failedModules = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="ModulesSettingsView"/> class.
    /// </summary>
    public ModulesSettingsView()
    {
        InitializeComponent();
        Unloaded += (_, _) => Detach();
    }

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
        EmptyText.Text = AppStrings.Get("Settings_Modules_Empty", "No modules are installed.");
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
        foreach (var state in modules)
        {
            ModuleList.Children.Add(CreateCard(state));
        }

        EmptyText.Visibility = modules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

        var toggle = new ToggleSwitch
        {
            IsOn = state.IsEnabled,
            IsEnabled = !_busyModules.Contains(module.Id),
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

        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = string.IsNullOrEmpty(metadata.IconGlyph) ? "" : metadata.IconGlyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(toggle);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(row);

        if (state.IsRunning && module is IModuleSettingsProvider provider)
        {
            body.Children.Add(CreateModuleSettingsExpander(module.Id, provider));
        }

        return new Border { Style = GetStyle("ModuleCardStyle"), Child = body };
    }

    private Expander CreateModuleSettingsExpander(string moduleId, IModuleSettingsProvider provider)
    {
        var expander = new Expander
        {
            Header = AppStrings.Get("Settings_Modules_ModuleSettings", "Module settings"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };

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
            Rebuild();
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
