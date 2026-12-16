using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ToolsModuleLocalizationTests
{
    [Fact]
    public async Task ToolsModuleUpdatesTraySectionTitlesWhenLanguageChangesAsync()
    {
        var localization = new LocalizationService(new InMemorySettingsStore(), () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        var trayHost = new TrayHost();

        var services = new ServiceCollection();
        services.AddSingleton<ILocalizationService>(localization);
        services.AddSingleton<ITrayHost>(trayHost);
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        services.AddSingleton<IPowerExecutionInterop>(new NoOpPowerExecutionInterop());
        services.AddSingleton<IHookService>(new NoOpHookService());
        services.AddSingleton<IHotkeyService>(new NoOpHotkeyService());

        var module = new ToolsModule();
        module.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        module.AttachServices(provider);

        await module.StartAsync(CancellationToken.None);
        Assert.Equal(10, trayHost.Sections.Count);
        Assert.Equal("Keep Awake", trayHost.Sections[0].Title);
        Assert.Equal("Cleaning Mode", trayHost.Sections[1].Title);
        Assert.Equal("Scratchpad", trayHost.Sections[2].Title);
        Assert.Equal("tools.scratchpad", trayHost.Sections[2].ModuleId);
        Assert.Equal("Command Bar", trayHost.Sections[3].Title);
        Assert.Equal("Quick Panel", trayHost.Sections[4].Title);
        Assert.Equal("Kill Process", trayHost.Sections[5].Title);
        Assert.Equal("Port Manager", trayHost.Sections[6].Title);
        Assert.Equal("Wallpapers", trayHost.Sections[7].Title);
        Assert.Equal("Color Picker", trayHost.Sections[8].Title);
        Assert.Equal("Radial Menu", trayHost.Sections[9].Title);

        await localization.SetLanguageAsync(AppLanguage.UkUa);
        Assert.Equal(10, trayHost.Sections.Count);
        Assert.Equal("Не засинати", trayHost.Sections[0].Title);
        Assert.Equal("Режим прибирання", trayHost.Sections[1].Title);
        Assert.Equal("Нотатки", trayHost.Sections[2].Title);
        Assert.Equal("Панель команд", trayHost.Sections[3].Title);
        Assert.Equal("Швидка панель", trayHost.Sections[4].Title);
        Assert.Equal("Завершення процесів", trayHost.Sections[5].Title);
        Assert.Equal("Менеджер портів", trayHost.Sections[6].Title);
        Assert.Equal("Шпалери", trayHost.Sections[7].Title);
        Assert.Equal("Піпетка", trayHost.Sections[8].Title);
        Assert.Equal("Радіальне меню", trayHost.Sections[9].Title);

        await localization.SetLanguageAsync(AppLanguage.EnUs);
        Assert.Equal(10, trayHost.Sections.Count);
        Assert.Equal("Keep Awake", trayHost.Sections[0].Title);
        Assert.Equal("Cleaning Mode", trayHost.Sections[1].Title);
        Assert.Equal("Scratchpad", trayHost.Sections[2].Title);
        Assert.Equal("Command Bar", trayHost.Sections[3].Title);
        Assert.Equal("Quick Panel", trayHost.Sections[4].Title);
        Assert.Equal("Kill Process", trayHost.Sections[5].Title);
        Assert.Equal("Port Manager", trayHost.Sections[6].Title);
        Assert.Equal("Wallpapers", trayHost.Sections[7].Title);
        Assert.Equal("Color Picker", trayHost.Sections[8].Title);
        Assert.Equal("Radial Menu", trayHost.Sections[9].Title);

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

    private sealed class NoOpHotkeyService : IHotkeyService
    {
        public HotkeyRegistrationResult CheckConflict(string moduleId, string actionId, HotkeyGesture gesture) =>
            HotkeyRegistrationResult.Ok();

        public IReadOnlyList<HotkeyRegistrationInfo> GetRegisteredHotkeys() => [];

        public HotkeyRegistrationResult Register(string moduleId, string actionId, HotkeyGesture gesture, Action callback) =>
            HotkeyRegistrationResult.Ok();

        public bool Unregister(string moduleId, string actionId) => false;

        public int UnregisterModule(string moduleId) => 0;
    }

    private sealed class NoOpHookService : IHookService
    {
        public int KeyboardSubscriberCount => 0;

        public int MouseSubscriberCount => 0;

        public int WinEventSubscriberCount => 0;

        public IDisposable SubscribeKeyboard(Action<KeyboardHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeMouse(Action<MouseHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeWinEvent(Action<WinEventHookEvent> handler) => new EmptyDisposable();

        public IDisposable SubscribeKeyboardInterception(Func<KeyboardHookEvent, bool> interceptor) => new EmptyDisposable();

        public IDisposable SubscribeMouseInterception(Func<MouseHookEvent, bool> interceptor) => new EmptyDisposable();

        private sealed class EmptyDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
