using WindowsTools.Core.Settings;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Display.Tests;

internal sealed class FakeMonitors : IDisplayMonitorInterop
{
    public List<DisplayMonitorDevice> Devices { get; } = [];

    /// <summary>VCP values per monitor id and code: (current, maximum). Missing entries mean "no DDC/CI answer".</summary>
    public Dictionary<(string Id, byte Code), (uint Current, uint Maximum)> Features { get; } = [];

    public List<(string Id, byte Code, uint Value)> Writes { get; } = [];

    public bool AcceptWrites { get; set; } = true;

    public IReadOnlyList<DisplayMonitorDevice> GetMonitors() => Devices.ToList();

    public bool TryGetVcpFeature(DisplayMonitorDevice monitor, byte code, out uint current, out uint maximum)
    {
        if (Features.TryGetValue((monitor.Id, code), out var value))
        {
            (current, maximum) = value;
            return true;
        }

        current = 0;
        maximum = 0;
        return false;
    }

    public bool TrySetVcpFeature(DisplayMonitorDevice monitor, byte code, uint value)
    {
        Writes.Add((monitor.Id, code, value));
        return AcceptWrites && Features.ContainsKey((monitor.Id, code));
    }

    public static DisplayMonitorDevice External(string id, string name = "Ext") => new(id, @"\\.\DISPLAY1", 0, name, false);

    public static DisplayMonitorDevice Internal(string id = "panel") => new(id, @"\\.\DISPLAY2", 0, string.Empty, true);
}

internal sealed class FakePanel : IInternalPanelBrightnessInterop
{
    public int? Brightness { get; set; }

    public List<int> Writes { get; } = [];

    public int? TryGetBrightness() => Brightness;

    public bool TrySetBrightness(int percent)
    {
        Writes.Add(percent);
        return Brightness is not null;
    }
}

internal sealed class FakeRadio : IBluetoothRadioInterop
{
    public bool? IsOn { get; set; } = true;

    /// <summary>How many of the next set calls fail before one succeeds.</summary>
    public int FailNextSets { get; set; }

    public List<bool> Sets { get; } = [];

    public Task<bool?> GetIsOnAsync(CancellationToken ct = default) => Task.FromResult(IsOn);

    public Task<bool> SetIsOnAsync(bool isOn, CancellationToken ct = default)
    {
        Sets.Add(isOn);
        if (IsOn is null)
        {
            return Task.FromResult(false);
        }

        if (FailNextSets > 0)
        {
            FailNextSets--;
            return Task.FromResult(false);
        }

        IsOn = isOn;
        return Task.FromResult(true);
    }
}

internal sealed class FakeNotifier : ISuspendResumeNotifier
{
    public Action<PowerTransition>? Handler { get; private set; }

    public int ActiveSubscriptions { get; private set; }

    public IDisposable Subscribe(Action<PowerTransition> handler)
    {
        Handler = handler;
        ActiveSubscriptions++;
        return new Subscription(this);
    }

    private sealed class Subscription(FakeNotifier owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner.ActiveSubscriptions--;
                owner.Handler = null;
            }
        }
    }
}

internal sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

    public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

    public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
        where T : class =>
        Task.FromResult(_sections.TryGetValue(sectionId, out var value) && value is T typed ? typed : defaultValue);

    public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
        where T : class
    {
        _sections[sectionId] = value;
        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
        return Task.CompletedTask;
    }
}
