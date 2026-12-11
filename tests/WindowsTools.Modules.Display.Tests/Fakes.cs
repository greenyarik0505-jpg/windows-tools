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

internal sealed class FakeHdrDisplays : IHdrDisplayInterop
{
    public List<HdrDisplayStatus> Displays { get; } = [];

    public IReadOnlyList<HdrDisplayStatus> GetDisplays() => Displays.ToList();

    public static HdrDisplayStatus Hdr(string id, bool isActive = true) => new(id, "HDR " + id, true, isActive, isActive ? 240 : null);
}

internal sealed class FakeScreenGain : IScreenColorGainInterop
{
    public bool Accept { get; set; } = true;

    /// <summary>Gain currently on screen; 1 means no boost.</summary>
    public float CurrentGain { get; private set; } = 1f;

    public List<float> Applied { get; } = [];

    public int Resets { get; private set; }

    public bool TryApplyGain(float gain)
    {
        Applied.Add(gain);
        if (!Accept)
        {
            return false;
        }

        CurrentGain = gain;
        return true;
    }

    public void Reset()
    {
        Resets++;
        CurrentGain = 1f;
    }
}

internal sealed class ManualTimeProvider : TimeProvider
{
    public List<ManualTimer> Timers { get; } = [];

    public int ActiveTimers => Timers.Count(t => !t.IsDisposed);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state);
        Timers.Add(timer);
        return timer;
    }

    /// <summary>Runs every live timer once, as if its period elapsed.</summary>
    public void Fire()
    {
        foreach (var timer in Timers.Where(t => !t.IsDisposed).ToList())
        {
            timer.Fire();
        }
    }

    internal sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        public bool IsDisposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => !IsDisposed;

        public void Dispose() => IsDisposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
