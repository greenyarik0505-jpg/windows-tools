using WindowsTools.Core.Commands;
using WindowsTools.Interop;
using WindowsTools.Modules.Tools.CleaningMode;
using WindowsTools.Modules.Tools.ColorPicker;
using WindowsTools.Modules.Tools.PortManager;
using WindowsTools.Modules.Tools.ProcessManager;
using WindowsTools.Modules.Tools.RadialMenu;
using WindowsTools.Modules.Tools.Scratchpad;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class ToolsUtilitiesTests : IDisposable
{
    private readonly string _tempDir;

    public ToolsUtilitiesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wt-tools-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ColorPickerFormatsHexRgbHslAndTracksHistory()
    {
        var picker = new ColorPickerService(new FakeScreenColorInterop((255, 128, 0)));
        var sampled = picker.SampleAt(10, 20);

        Assert.NotNull(sampled);
        Assert.Equal("#FF8000", sampled.Value.Format(ColorOutputFormat.Hex));
        Assert.Equal("rgb(255, 128, 0)", sampled.Value.Format(ColorOutputFormat.Rgb));
        Assert.StartsWith("hsl(", sampled.Value.Format(ColorOutputFormat.Hsl), StringComparison.Ordinal);
        Assert.Single(picker.History);
    }

    [Fact]
    public void RadialMenuHitTestHandlesDeadZoneAndSectors()
    {
        var registry = new CommandRegistry();
        var radial = new RadialMenuService(registry) { DeadZoneRadius = 20 };

        Assert.Equal(-1, radial.HitTestSector(5, 5, 4));
        Assert.Equal(0, radial.HitTestSector(0, -50, 4));
        Assert.Equal(1, radial.HitTestSector(50, 0, 4));
        Assert.Equal(2, radial.HitTestSector(0, 50, 4));
        Assert.Equal(3, radial.HitTestSector(-50, 0, 4));
    }

    [Fact]
    public async Task ScratchpadPersistsMultipleNotesAtomically()
    {
        var service = new ScratchpadService(_tempDir);
        var note1 = new ScratchpadNote { Title = "First", Content = "Body 1", AlwaysOnTop = true };
        var note2 = new ScratchpadNote { Title = "Second", Content = "Body 2" };

        await service.SaveNoteAsync(note1);
        await service.SaveNoteAsync(note2);

        var loaded = await service.LoadAllAsync();
        Assert.Equal(2, loaded.Count);
        Assert.Contains(loaded, n => n.Title == "First" && n.AlwaysOnTop);
    }

    [Fact]
    public void CleaningModeReleasesTimerOnExit()
    {
        using var controller = new CleaningModeController();
        controller.Enter(TimeSpan.FromMinutes(2));
        Assert.True(controller.IsActive);
        Assert.True(controller.HasActiveTimer);

        controller.Exit();
        Assert.False(controller.IsActive);
        Assert.False(controller.HasActiveTimer);
    }

    [Fact]
    public void ProcessManagerProtectsCriticalSystemProcessesAndRequiresTreeConfirmation()
    {
        Assert.True(ProcessManagerService.IsCriticalSystemProcess("lsass"));
        Assert.True(ProcessManagerService.IsCriticalSystemProcess("csrss"));
        Assert.False(ProcessManagerService.IsCriticalSystemProcess("notepad"));

        var unconfirmed = ProcessManagerService.KillProcess(999999, entireProcessTree: true, confirmedTree: false);
        Assert.False(unconfirmed.Succeeded);
        Assert.Equal("TreeTerminationRequiresConfirmation", unconfirmed.ErrorReason);
    }

    [Fact]
    public void PortManagerFiltersByPortAndProcessName()
    {
        var sample = new[]
        {
            new ListeningPortInfo(PortProtocol.Tcp, "127.0.0.1", 5000, 100, "dotnet"),
            new ListeningPortInfo(PortProtocol.Udp, "0.0.0.0", 8080, 200, "nginx")
        };

        var byPort = PortManagerService.FilterPorts(sample, "5000");
        Assert.Single(byPort);
        Assert.Equal("dotnet", byPort[0].ProcessName);

        var byName = PortManagerService.FilterPorts(sample, "nginx");
        Assert.Single(byName);
        Assert.Equal(8080, byName[0].Port);
    }

    private sealed class FakeScreenColorInterop((byte R, byte G, byte B) color) : IScreenColorInterop
    {
        public (byte R, byte G, byte B)? GetPixelColor(int screenX, int screenY) => color;
    }
}
