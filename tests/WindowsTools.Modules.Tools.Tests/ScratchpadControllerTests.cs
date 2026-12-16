using WindowsTools.Core.Settings;
using WindowsTools.Modules.Tools.Scratchpad;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ScratchpadControllerTests
{
    [Fact]
    public async Task AddPinUpdateDeletePersistsAndOrdersNotes()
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

    [Fact]
    public async Task AddNoteRejectsBlankTitle()
    {
        var controller = new ScratchpadController(new InMemorySettingsStore());

        await Assert.ThrowsAsync<ArgumentException>(() => controller.AddNoteAsync("   ", "content"));
        Assert.Empty(controller.Notes);
    }

    [Fact]
    public async Task ConcurrentMutationsPersistEveryNote()
    {
        var store = new InMemorySettingsStore();
        var controller = new ScratchpadController(store);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            controller.AddNoteAsync($"Title {i}", $"Content {i}")));

        Assert.Equal(20, controller.Notes.Count);

        var reloaded = new ScratchpadController(store);
        await reloaded.LoadAsync();
        Assert.Equal(20, reloaded.Notes.Count);
        Assert.Equal(
            Enumerable.Range(0, 20).Select(i => $"Content {i}").OrderBy(c => c),
            reloaded.Notes.Select(n => n.Content).OrderBy(c => c));
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _store = [];

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string section, T defaultValue, CancellationToken ct = default)
            where T : class
        {
            lock (_store)
            {
                return Task.FromResult(_store.TryGetValue(section, out var val) && val is T typed ? typed : defaultValue);
            }
        }

        public Task SaveAsync<T>(string section, T value, CancellationToken ct = default)
            where T : class
        {
            lock (_store)
            {
                _store[section] = value;
            }

            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(section));
            return Task.CompletedTask;
        }
    }
}
