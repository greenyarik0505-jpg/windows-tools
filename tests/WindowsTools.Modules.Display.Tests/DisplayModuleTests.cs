using System.Globalization;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Tray;
using Xunit;

namespace WindowsTools.Modules.Display.Tests;

public sealed class DisplayModuleTests
{
    private LocalizationService? _localization;

    [Fact]
    public async Task StartAddsTraySectionAndStopRemovesItAsync()
    {
        var (module, trayHost) = await CreateAsync();
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            var section = Assert.Single(trayHost.Sections);
            Assert.Equal("Displays", section.Title);
            Assert.Equal(DisplayModule.ModuleId, section.ModuleId);

            await module.StopAsync(CancellationToken.None);
            Assert.Empty(trayHost.Sections);
        }
    }

    [Fact]
    public async Task ModuleNameFollowsTheLanguageAsync()
    {
        var (module, trayHost) = await CreateAsync();
        using (module)
        {
            Assert.Equal("Displays", module.Metadata.Name);
            await module.StartAsync(CancellationToken.None);

            await _localization!.SetLanguageAsync(AppLanguage.UkUa);

            Assert.Equal("Дисплеї", module.Metadata.Name);
            Assert.Equal("Дисплеї", Assert.Single(trayHost.Sections).Title);
            await module.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StoppedModuleDoesNotReactToLanguageChangesAsync()
    {
        var (module, trayHost) = await CreateAsync();
        using (module)
        {
            await module.StartAsync(CancellationToken.None);
            await module.StopAsync(CancellationToken.None);

            await _localization!.SetLanguageAsync(AppLanguage.UkUa);

            Assert.Empty(trayHost.Sections);
        }
    }

    private async Task<(DisplayModule Module, TrayHost TrayHost)> CreateAsync()
    {
        _localization = new LocalizationService(new InMemorySettingsStore(), () => CultureInfo.GetCultureInfo("en-US"));
        await _localization.InitializeAsync();
        var trayHost = new TrayHost();
        var module = new DisplayModule(_localization, trayHost, new FakeMonitors(), new FakePanel());
        return (module, trayHost);
    }
}
