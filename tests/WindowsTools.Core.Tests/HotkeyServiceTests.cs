using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Hotkeys;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for <see cref="HotkeyService"/>, covering registration, conflicts, and event dispatch.
/// </summary>
public sealed class HotkeyServiceTests
{
    /// <summary>
    /// Verifies a hotkey gesture round-trips through JSON serialization and string parsing.
    /// </summary>
    [Fact]
    public void HotkeyGestureRoundTripsThroughJsonAndString()
    {
        var original = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x56);

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<HotkeyGesture>(json);

        Assert.Equal(original, deserialized);
        Assert.Equal("Ctrl+Shift+V", original.ToString());
        Assert.True(HotkeyGesture.TryParse("Ctrl+Shift+V", out var parsed));
        Assert.Equal(original, parsed);
    }

    /// <summary>
    /// Verifies registering the same gesture for a different module reports a module conflict.
    /// </summary>
    [Fact]
    public void RegisterDetectsModuleConflictAndReturnsClearError()
    {
        using var backend = new FakeHotkeyBackend();
        using var service = new HotkeyService(backend, NullLogger<HotkeyService>.Instance);
        var gesture = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x43);

        var first = service.Register("clipboard", "open-history", gesture, () => { });
        var second = service.Register("snap", "toggle-zones", gesture, () => { });

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Equal(HotkeyConflictKind.ModuleConflict, second.ConflictKind);
        Assert.Equal("clipboard", second.ConflictingModuleId);
        Assert.Contains("clipboard", second.ErrorMessage);
    }

    /// <summary>
    /// Verifies registering a gesture that conflicts with a system hotkey reports a system conflict.
    /// </summary>
    [Fact]
    public void RegisterDetectsSystemConflictWhenBackendRejects()
    {
        using var backend = new FakeHotkeyBackend { FailSystemRegistration = true };
        using var service = new HotkeyService(backend, NullLogger<HotkeyService>.Instance);
        var gesture = new HotkeyGesture(HotkeyModifiers.Win, 0x4C);

        var result = service.Register("capture", "screenshot", gesture, () => { });

        Assert.False(result.Success);
        Assert.Equal(HotkeyConflictKind.SystemConflict, result.ConflictKind);
        Assert.NotNull(result.ErrorMessage);
    }

    /// <summary>
    /// Verifies unregistering a module removes all hotkeys registered by that module.
    /// </summary>
    [Fact]
    public void UnregisterModuleRemovesAllHotkeysForDisabledModule()
    {
        using var backend = new FakeHotkeyBackend();
        using var service = new HotkeyService(backend, NullLogger<HotkeyService>.Instance);

        service.Register("clipboard", "a", new HotkeyGesture(HotkeyModifiers.Control, 0x31), () => { });
        service.Register("clipboard", "b", new HotkeyGesture(HotkeyModifiers.Control, 0x32), () => { });
        service.Register("snap", "c", new HotkeyGesture(HotkeyModifiers.Control, 0x33), () => { });

        var removed = service.UnregisterModule("clipboard");

        Assert.Equal(2, removed);
        Assert.Single(service.GetRegisteredHotkeys());
        Assert.Equal(1, backend.ActiveCount);
    }

    /// <summary>
    /// Verifies a pressed hotkey dispatches its callback through the UI synchronization context.
    /// </summary>
    [Fact]
    public void HotkeyPressedDispatchesCallbackToUiSynchronizationContext()
    {
        using var backend = new FakeHotkeyBackend();
        var syncContext = new RecordingSynchronizationContext();
        using var service = new HotkeyService(backend, NullLogger<HotkeyService>.Instance, syncContext);
        var called = false;

        service.Register("audio", "mute", new HotkeyGesture(HotkeyModifiers.Alt, 0x4D), () => called = true);
        backend.SimulatePress(1);

        Assert.True(syncContext.WasPosted);
        Assert.True(called);
    }

    private sealed class FakeHotkeyBackend : IHotkeyBackend
    {
        private readonly HashSet<int> _ids = [];

        public bool FailSystemRegistration { get; set; }

        public int ActiveCount => _ids.Count;

        public event Action<int>? HotkeyPressed;

        public bool Register(int id, HotkeyModifiers modifiers, int virtualKey)
        {
            if (FailSystemRegistration)
            {
                return false;
            }

            return _ids.Add(id);
        }

        public bool Unregister(int id) => _ids.Remove(id);

        public void SimulatePress(int id) => HotkeyPressed?.Invoke(id);

        public void Dispose() => _ids.Clear();
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        public bool WasPosted { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            WasPosted = true;
            d(state);
        }
    }
}
