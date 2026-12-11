using WindowsTools.Core.Settings;
using WindowsTools.Modules.Tools.Scratchpad;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ScratchpadControllerTests
{
    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _store = [];

        public Task<T> LoadAsync<T>(string section, T defaultValue, CancellationToken ct = default)
            where T : class =>
            Task.FromResult(_store.TryGetValue(section, out var val) ? (T)val : defaultValue);

        public Task SaveAsync<T>(string section, T value, CancellationToken ct = default)
            where T : class
        {
            _store[section] = value;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AddPinUpdateDelete_PersistsAndOrdersNotes()
    {
        var store = new InMemorySettingsStore();
        var controller = new ScratchpadController(store);

        var first = await controller.AddNoteAsync("First", "Buy milk");
        var second = await controller.AddNoteAsync("Second", "Call Alice");

        await controller.TogglePinAsync(first.Id);
        Assert.Equal(first.Id, controller.Notes[0].Id);
        Assert.True(controller.Notes[0].IsPinned);

        Assert.True(await controller.UpdateContentAsync(second.Id, "Call Bob"));
        Assert.Equal("Call Bob", controller.Notes.Single(n => n.Id == second.Id).Content);

        Assert.True(await controller.DeleteNoteAsync(first.Id));
        Assert.Single(controller.Notes);

        var reloaded = new ScratchpadController(store);
        await reloaded.LoadAsync();
        Assert.Single(reloaded.Notes);
        Assert.Equal("Call Bob", reloaded.Notes[0].Content);
    }
}
