using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using WindowsTools.Core.Localization;
using WindowsTools.Modules.Cleaner.Cleanup;
using WindowsTools.Modules.Cleaner.Uninstaller;
using WindowsTools.Modules.Cleaner.Winget;

namespace WindowsTools.Modules.Cleaner;

/// <summary>
/// Module settings UI for cleanup, uninstalling apps with leftovers, and winget updates.
/// Built in code so the module project needs no XAML compiler.
/// </summary>
internal sealed class CleanerSettingsView
{
    private readonly WingetUpdateService _winget;
    private readonly ILocalizationService _localization;
    private readonly string _backupDirectory;

    private readonly StackPanel _root = new() { Spacing = 12 };

    private const int _maxDisplayedCleanupItems = 500;

    private readonly StackPanel _cleanupList = new() { Spacing = 4 };
    private readonly CheckBox _cleanupSelectAll = new() { IsEnabled = false };
    private readonly TextBlock _cleanupStatus = CreateStatus();
    private IReadOnlyList<CleanupCandidate> _cleanupCandidates = [];

    private readonly ComboBox _appsCombo = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _leftoverList = new() { Spacing = 4 };
    private readonly TextBlock _uninstallerStatus = CreateStatus();
    private IReadOnlyList<InstalledAppEntry> _apps = [];
    private IReadOnlyList<LeftoverCandidate> _leftovers = [];

    private readonly StackPanel _wingetList = new() { Spacing = 4 };
    private readonly StackPanel _wingetResults = new() { Spacing = 2 };
    private readonly TextBlock _wingetStatus = CreateStatus();
    private IReadOnlyList<WingetPackageUpdate> _updates = [];

    public CleanerSettingsView(
        WingetUpdateService winget,
        ILocalizationService localization)
    {
        _winget = winget;
        _localization = localization;
        _backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WindowsTools",
            "cleaner-backups");
    }

    public UIElement Create()
    {
        _root.Children.Add(CreateCleanupSection());
        _root.Children.Add(CreateUninstallerSection());
        _root.Children.Add(CreateWingetSection());
        return _root;
    }

    private string L(string key) => _localization.GetString(CleanerModule.ModuleId, key);

    private static TextBlock CreateStatus() => new()
    {
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.75
    };

    private static Expander CreateExpander(string header, UIElement content)
    {
        var expander = new Expander
        {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = false
        };
        expander.Content = content;
        return expander;
    }

    // ------------------------------------------------------------------ cleanup

    private Expander CreateCleanupSection()
    {
        var panel = new StackPanel { Spacing = 8 };

        var scan = new Button { Content = L("Cleanup_Scan") };
        scan.Click += OnScanCleanup;

        var delete = new Button { Content = L("Cleanup_DeleteSelected") };
        delete.Click += OnDeleteCleanup;

        _cleanupSelectAll.Content = L("Cleanup_SelectAll");
        _cleanupSelectAll.Checked += OnCleanupSelectAllChanged;
        _cleanupSelectAll.Unchecked += OnCleanupSelectAllChanged;

        panel.Children.Add(scan);
        panel.Children.Add(_cleanupSelectAll);
        panel.Children.Add(_cleanupList);
        panel.Children.Add(delete);
        panel.Children.Add(_cleanupStatus);
        return CreateExpander(L("Cleanup_Title"), panel);
    }

    private async void OnScanCleanup(object sender, RoutedEventArgs e) => await ScanCleanupAsync();

    private async Task ScanCleanupAsync()
    {
        _cleanupList.Children.Clear();
        _cleanupSelectAll.IsChecked = false;
        _cleanupSelectAll.IsEnabled = false;
        _cleanupStatus.Text = L("Cleanup_Scanning");
        _cleanupCandidates = await CleanupScanner.ScanAsync(CleanupScanner.GetDefaultRules());

        // A temp folder can hold tens of thousands of files; building a checkbox for each one
        // would freeze the settings window. The rest is handled by deleting this batch and rescanning.
        foreach (var candidate in _cleanupCandidates.Take(_maxDisplayedCleanupItems))
        {
            _cleanupList.Children.Add(new CheckBox
            {
                Content = $"{candidate.FilePath} ({FormatSize(candidate.SizeBytes)})",
                Tag = candidate
            });
        }

        _cleanupSelectAll.IsEnabled = _cleanupCandidates.Count > 0;
        var totalSize = FormatSize(_cleanupCandidates.Sum(static candidate => candidate.SizeBytes));
        var status = L("Cleanup_Found")
            .Replace("{0}", _cleanupCandidates.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", totalSize, StringComparison.Ordinal);
        if (_cleanupCandidates.Count > _maxDisplayedCleanupItems)
        {
            status += " " + L("Cleanup_Truncated").Replace(
                "{0}",
                _maxDisplayedCleanupItems.ToString(CultureInfo.CurrentCulture),
                StringComparison.Ordinal);
        }

        _cleanupStatus.Text = status;
    }

    private void OnCleanupSelectAllChanged(object sender, RoutedEventArgs e)
    {
        var isChecked = _cleanupSelectAll.IsChecked == true;
        foreach (var box in _cleanupList.Children.OfType<CheckBox>())
        {
            box.IsChecked = isChecked;
        }
    }

    private async void OnDeleteCleanup(object sender, RoutedEventArgs e)
    {
        var selected = _cleanupList.Children
            .OfType<CheckBox>()
            .Where(static box => box.IsChecked == true)
            .Select(static box => (CleanupCandidate)box.Tag)
            .ToList();

        if (selected.Count == 0)
        {
            _cleanupStatus.Text = L("Cleanup_NothingSelected");
            return;
        }

        if (!await ConfirmAsync(
                L("Cleanup_ConfirmTitle"),
                L("Cleanup_ConfirmBody").Replace("{0}", selected.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)))
        {
            return;
        }

        var result = CleanupScanner.DeleteReviewed(
            selected,
            CleanupScanner.GetDefaultRules(),
            confirmed: true);

        _cleanupStatus.Text = L("Cleanup_Deleted")
            .Replace("{0}", result.DeletedCount.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", result.FailedPaths.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);

        await ScanCleanupAsync();
    }

    // ------------------------------------------------------------------ uninstaller

    private Expander CreateUninstallerSection()
    {
        var panel = new StackPanel { Spacing = 8 };

        var load = new Button { Content = L("Uninstaller_LoadApps") };
        load.Click += OnLoadApps;

        var uninstall = new Button { Content = L("Uninstaller_Uninstall") };
        uninstall.Click += OnUninstall;

        var find = new Button { Content = L("Uninstaller_FindLeftovers") };
        find.Click += OnFindLeftovers;

        var remove = new Button { Content = L("Uninstaller_RemoveSelected") };
        remove.Click += OnRemoveLeftovers;

        panel.Children.Add(load);
        panel.Children.Add(_appsCombo);
        panel.Children.Add(uninstall);
        panel.Children.Add(find);
        panel.Children.Add(_leftoverList);
        panel.Children.Add(remove);
        panel.Children.Add(_uninstallerStatus);
        return CreateExpander(L("Uninstaller_Title"), panel);
    }

    private void OnLoadApps(object sender, RoutedEventArgs e)
    {
        _apps = AppUninstallerService.ScanInstalledApps();
        _appsCombo.Items.Clear();
        foreach (var app in _apps)
        {
            _appsCombo.Items.Add($"{app.DisplayName} {app.Version}");
        }

        if (_appsCombo.Items.Count > 0)
        {
            _appsCombo.SelectedIndex = 0;
        }

        _uninstallerStatus.Text = L("Uninstaller_AppsLoaded").Replace(
            "{0}",
            _apps.Count.ToString(CultureInfo.CurrentCulture),
            StringComparison.Ordinal);
    }

    private void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (SelectedApp() is not { } app)
        {
            return;
        }

        var process = AppUninstallerService.StartUninstaller(app);
        _uninstallerStatus.Text = process is null
            ? L("Uninstaller_StartFailed")
            : L("Uninstaller_Started").Replace("{0}", app.DisplayName, StringComparison.Ordinal);
    }

    private void OnFindLeftovers(object sender, RoutedEventArgs e)
    {
        if (SelectedApp() is not { } app)
        {
            return;
        }

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };

        _leftovers = [.. AppUninstallerService.FindLeftoverDirectories(app, roots), .. AppUninstallerService.FindLeftoverRegistryKeys(app)];
        _leftoverList.Children.Clear();
        foreach (var leftover in _leftovers)
        {
            _leftoverList.Children.Add(new CheckBox
            {
                Content = leftover.IsRegistryKey ? $"Registry: {leftover.TargetPath}" : leftover.TargetPath,
                Tag = leftover
            });
        }

        _uninstallerStatus.Text = L("Uninstaller_LeftoversFound").Replace(
            "{0}",
            _leftovers.Count.ToString(CultureInfo.CurrentCulture),
            StringComparison.Ordinal);
    }

    private async void OnRemoveLeftovers(object sender, RoutedEventArgs e)
    {
        foreach (var box in _leftoverList.Children.OfType<CheckBox>())
        {
            ((LeftoverCandidate)box.Tag).IsSelected = box.IsChecked == true;
        }

        var selected = _leftovers.Count(static l => l.IsSelected);
        if (selected == 0)
        {
            _uninstallerStatus.Text = L("Uninstaller_NothingSelected");
            return;
        }

        if (!await ConfirmAsync(
                L("Uninstaller_ConfirmTitle"),
                L("Uninstaller_ConfirmBody")
                    .Replace("{0}", selected.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
                    .Replace("{1}", _backupDirectory, StringComparison.Ordinal)))
        {
            return;
        }

        var removed = AppUninstallerService.RemoveSelectedLeftovers(_leftovers, _backupDirectory, confirmed: true);
        _uninstallerStatus.Text = L("Uninstaller_Removed").Replace(
            "{0}",
            removed.ToString(CultureInfo.CurrentCulture),
            StringComparison.Ordinal);
        OnFindLeftovers(sender, e);
    }

    private InstalledAppEntry? SelectedApp() =>
        _appsCombo.SelectedIndex >= 0 && _appsCombo.SelectedIndex < _apps.Count
            ? _apps[_appsCombo.SelectedIndex]
            : null;

    // ------------------------------------------------------------------ winget

    private Expander CreateWingetSection()
    {
        var panel = new StackPanel { Spacing = 8 };

        var check = new Button { Content = L("Winget_CheckUpdates") };
        check.Click += OnCheckUpdates;

        var update = new Button { Content = L("Winget_UpdateSelected") };
        update.Click += OnUpdateSelected;

        var updateAll = new Button { Content = L("Winget_UpdateAll") };
        updateAll.Click += OnUpdateAll;

        var exclude = new Button { Content = L("Winget_ExcludeSelected") };
        exclude.Click += OnExcludeSelected;

        panel.Children.Add(check);
        panel.Children.Add(_wingetList);
        panel.Children.Add(update);
        panel.Children.Add(updateAll);
        panel.Children.Add(exclude);
        panel.Children.Add(_wingetResults);
        panel.Children.Add(_wingetStatus);
        return CreateExpander(L("Winget_Title"), panel);
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e) => await CheckUpdatesAsync();

    private async Task CheckUpdatesAsync()
    {
        _wingetList.Children.Clear();
        _wingetResults.Children.Clear();
        if (!await WingetUpdateService.IsWingetAvailableAsync())
        {
            _wingetStatus.Text = L("Winget_NotInstalled");
            var store = new Button { Content = L("Winget_OpenStore") };
            store.Click += async (_, _) =>
                await Launcher.LaunchUriAsync(new Uri("ms-windows-store://pdp/?productid=9NBLGGH4NNS1"));
            _wingetList.Children.Add(store);
            return;
        }

        _wingetStatus.Text = L("Winget_Checking");
        _updates = await _winget.GetUpdatesAsync();
        foreach (var update in _updates)
        {
            _wingetList.Children.Add(new CheckBox
            {
                Content = $"{update.Name}: {update.CurrentVersion} → {update.AvailableVersion} ({update.Id})",
                Tag = update,
                IsChecked = true
            });
        }

        _wingetStatus.Text = L("Winget_UpdatesFound").Replace(
            "{0}",
            _updates.Count.ToString(CultureInfo.CurrentCulture),
            StringComparison.Ordinal);
    }

    private void OnUpdateAll(object sender, RoutedEventArgs e)
    {
        foreach (var box in _wingetList.Children.OfType<CheckBox>())
        {
            box.IsChecked = true;
        }

        OnUpdateSelected(sender, e);
    }

    private async void OnUpdateSelected(object sender, RoutedEventArgs e)
    {
        var selected = SelectedWingetPackages();
        if (selected.Count == 0)
        {
            _wingetStatus.Text = L("Winget_NothingSelected");
            return;
        }

        _wingetResults.Children.Clear();
        var progress = new Progress<WingetUpdateProgress>(p =>
        {
            _wingetStatus.Text = $"{p.Completed}/{p.Total}";
            _wingetResults.Children.Add(new TextBlock
            {
                Text = $"{(p.UpdateResult.Success ? "✔" : "✖")} {p.UpdateResult.PackageId} — {p.UpdateResult.Message}",
                TextWrapping = TextWrapping.Wrap
            });
        });

        _wingetStatus.Text = L("Winget_Updating");
        var results = await WingetUpdateService.UpdateManyAsync(selected, progress);
        var succeeded = results.Count(static r => r.Success);
        _wingetStatus.Text = L("Winget_UpdateFinished")
            .Replace("{0}", succeeded.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", (results.Count - succeeded).ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
    }

    private async void OnExcludeSelected(object sender, RoutedEventArgs e)
    {
        var selected = SelectedWingetPackages();
        foreach (var package in selected)
        {
            await _winget.ExcludePackageAsync(package.Id);
        }

        _wingetStatus.Text = L("Winget_Excluded").Replace(
            "{0}",
            selected.Count.ToString(CultureInfo.CurrentCulture),
            StringComparison.Ordinal);
        await CheckUpdatesAsync();
    }

    private List<WingetPackageUpdate> SelectedWingetPackages() =>
        _wingetList.Children
            .OfType<CheckBox>()
            .Where(static box => box.IsChecked == true)
            .Select(static box => (WingetPackageUpdate)box.Tag)
            .ToList();

    // ------------------------------------------------------------------ helpers

    private async Task<bool> ConfirmAsync(string title, string body)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = body,
            PrimaryButtonText = L("Common_Yes"),
            CloseButtonText = L("Common_Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        >= 1024L => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };
}
