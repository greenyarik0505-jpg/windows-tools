using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Installing;

namespace WindowsTools.App.Services;

/// <summary>Shared WinUI dialog helpers for per-user installation and uninstallation.</summary>
internal static class InstallerDialogHelper
{
    public static async Task<bool> RunUninstallFlowAsync(
        XamlRoot xamlRoot,
        AppInstallerService installerService,
        Func<Task>? beforeFinishAsync = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = AppStrings.Get("Install_UninstallDialog_Title", "Uninstall WindowsTools"),
            Content = AppStrings.Get(
                "Install_UninstallDialog_Body",
                "Remove WindowsTools from your user profile and Apps & Features. Choose whether to keep your saved settings:"),
            PrimaryButtonText = AppStrings.Get("Install_UninstallDialog_Keep", "Keep settings"),
            SecondaryButtonText = AppStrings.Get("Install_UninstallDialog_Erase", "Erase settings"),
            CloseButtonText = AppStrings.Get("Install_UninstallDialog_Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None)
        {
            return false;
        }

        var keepSettings = result == ContentDialogResult.Primary;
        await installerService.UninstallAsync(
            keepSettings: keepSettings,
            runningBaseDirectory: AppContext.BaseDirectory);

        if (beforeFinishAsync is not null)
        {
            await beforeFinishAsync();
        }

        return true;
    }
}
