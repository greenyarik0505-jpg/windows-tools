using WindowsTools.Modules.Audio.Devices;
using WindowsTools.Modules.Audio.Mixer;

namespace WindowsTools.Modules.Audio.Tests;

public sealed class AudioControllersTests
{
    private sealed class FakeSessionService : IAudioSessionService
    {
        public float LastVolume { get; private set; }
        public Task<IReadOnlyList<AudioSessionInfo>> GetSessionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioSessionInfo>>(
            [
                new AudioSessionInfo("s1", "Spotify", 0.5f, false),
                new AudioSessionInfo("s2", "Chrome", 0.8f, false)
            ]);

        public Task SetVolumeAsync(string sessionId, float volume, CancellationToken ct = default)
        {
            LastVolume = volume;
            return Task.CompletedTask;
        }

        public Task SetMuteAsync(string sessionId, bool isMuted, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeDeviceService : IAudioDeviceService
    {
        public string? DefaultId { get; private set; } = "d1";
        public bool MicMuted { get; private set; }

        public Task<IReadOnlyList<AudioDeviceInfo>> GetOutputDevicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AudioDeviceInfo>>(
            [
                new AudioDeviceInfo("d1", "Speakers", DefaultId == "d1"),
                new AudioDeviceInfo("d2", "Headphones", DefaultId == "d2")
            ]);

        public Task SetDefaultOutputDeviceAsync(string deviceId, CancellationToken ct = default)
        {
            DefaultId = deviceId;
            return Task.CompletedTask;
        }

        public Task<bool> IsMicrophoneMutedAsync(CancellationToken ct = default) => Task.FromResult(MicMuted);

        public Task SetMicrophoneMutedAsync(bool isMuted, CancellationToken ct = default)
        {
            MicMuted = isMuted;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task VolumeMixer_PinsAndClampsBoostVolume()
    {
        var svc = new FakeSessionService();
        var mixer = new VolumeMixerController(svc);
        mixer.TogglePin("s2");

        var ordered = await mixer.GetOrderedSessionsAsync();
        Assert.Equal("s2", ordered[0].Id);
        Assert.True(ordered[0].IsPinned);

        await mixer.SetVolumeAsync("s1", 3.0f);
        Assert.Equal(VolumeMixerController.MaxBoostVolume, svc.LastVolume);
    }

    [Fact]
    public async Task OutputSwitcherAndPriorityAndMicMuteAndMediaBlocker_Work()
    {
        var svc = new FakeDeviceService();
        var switcher = new OutputSwitcherController(svc);
        var next = await switcher.CycleNextAsync();
        Assert.Equal("d2", next?.Id);

        var priority = new DevicePriorityController(svc);
        priority.SetPriorityOrder(["missing", "d1"]);
        var chosen = await priority.ApplyHighestPriorityAsync();
        Assert.Equal("d1", chosen?.Id);

        var mic = new MicrophoneMuteController(svc);
        Assert.True(await mic.ToggleMuteAsync());
        Assert.False(await mic.ToggleMuteAsync());

        var blocker = new MediaKeyBlockerController { IsEnabled = true };
        Assert.True(blocker.ShouldBlockMediaLaunchKey(0xB5));
        Assert.False(blocker.ShouldBlockMediaLaunchKey(0x41));
    }
}
