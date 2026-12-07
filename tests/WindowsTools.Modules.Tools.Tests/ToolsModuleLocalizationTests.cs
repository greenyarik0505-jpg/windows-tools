using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ToolsModuleLocalizationTests
{
    [Fact]
    public async Task ToolsModuleUpdatesTraySectionTitleWhenLanguageChangesAsync()
    {
        var localization = new LocalizationService(new InMemorySettingsStore(), () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        var trayHost = new TrayHost();

        var services = new ServiceCollection();
        services.AddSingleton<ILocalizationService>(localization);
        services.AddSingleton<ITrayHost>(trayHost);
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        services.AddSingleton<IPowerExecutionInterop>(new NoOpPowerExecutionInterop());

        var module = new ToolsModule();
        module.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        module.AttachServices(provider);

        await module.StartAsync(CancellationToken.None);
        Assert.Single(trayHost.Sections);
        Assert.Equal("Keep Awake", trayHost.Sections[0].Title);

        await localization.SetLanguageAsync(AppLanguage.UkUa);
        Assert.Single(trayHost.Sections);
        Assert.Equal("Не засинати", trayHost.Sections[0].Title);

        await localization.SetLanguageAsync(AppLanguage.EnUs);
        Assert.Single(trayHost.Sections);
        Assert.Equal("Keep Awake", trayHost.Sections[0].Title);

        await module.StopAsync(CancellationToken.None);
        Assert.Empty(trayHost.Sections);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
            where T : class
        {
            if (_sections.TryGetValue(sectionId, out var value) && value is T typed)
            {
                return Task.FromResult(typed);
            }

            return Task.FromResult(defaultValue);
        }

        public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
            where T : class
        {
            _sections[sectionId] = value;
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpPowerExecutionInterop : IPowerExecutionInterop
    {
        public bool PreventSleep(bool keepDisplayOn) => true;

        public bool RestoreDefault() => true;
    }
}
