using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Startup;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for <see cref="AutostartService"/> and <see cref="AutostartCommand"/>.
/// </summary>
public sealed class AutostartTests
{
    internal const string TestAppPath = @"C:\Users\Test User\AppData\Local\Programs\WindowsTools\WindowsTools.App.exe";

    /// <summary>Enabling writes a quoted command with the autostart argument; disabling removes it.</summary>
    [Fact]
    public void EnableAndDisableRoundTrip()
    {
        var store = new FakeStore();
        var service = CreateService(store);

        Assert.True(service.TrySetEnabled(true));
        Assert.Equal($"\"{TestAppPath}\" --autostart", store.Command);
        Assert.Equal(AutostartState.Enabled, service.GetState());

        Assert.True(service.TrySetEnabled(false));
        Assert.Null(store.Command);
        Assert.Equal(AutostartState.Disabled, service.GetState());
    }

    /// <summary>State follows the system: an entry deleted outside the app reads as disabled.</summary>
    [Fact]
    public void StateReflectsManualRemoval()
    {
        var store = new FakeStore();
        var service = CreateService(store);
        service.TrySetEnabled(true);

        store.Command = null;

        Assert.Equal(AutostartState.Disabled, service.GetState());
    }

    /// <summary>An entry turned off in Task Manager is reported separately and re-enabled by turning it on.</summary>
    [Fact]
    public void TaskManagerDisableIsReportedAndCanBeUndone()
    {
        var store = new FakeStore { Command = AutostartCommand.Build(TestAppPath), Approved = false };
        var service = CreateService(store);

        Assert.Equal(AutostartState.DisabledBySystem, service.GetState());

        service.TrySetEnabled(true);

        Assert.Equal(AutostartState.Enabled, service.GetState());
    }

    /// <summary>A refused registry write is reported as failure instead of crashing the settings window.</summary>
    [Fact]
    public void RefusedWriteReturnsFalse()
    {
        var store = new FakeStore { ThrowOnWrite = true };
        var service = CreateService(store);

        Assert.False(service.TrySetEnabled(true));
        Assert.Equal(AutostartState.Disabled, service.GetState());
    }

    /// <summary>After the app folder is moved, the entry is re-pointed at the running executable.</summary>
    [Fact]
    public void RepairRewritesEntryWhenRegisteredExeIsGone()
    {
        var store = new FakeStore { Command = AutostartCommand.Build(@"D:\Old Place\WindowsTools.App.exe") };
        var service = CreateService(store, fileExists: _ => false);

        Assert.True(service.RepairIfMoved());
        Assert.Equal(AutostartCommand.Build(TestAppPath), store.Command);
    }

    /// <summary>Another copy that still exists (for example an installed build next to a dev build) is left alone.</summary>
    [Fact]
    public void RepairKeepsEntryOfAnotherExistingCopy()
    {
        var other = AutostartCommand.Build(@"D:\Installed\WindowsTools.App.exe");
        var store = new FakeStore { Command = other };
        var service = CreateService(store, fileExists: _ => true);

        Assert.False(service.RepairIfMoved());
        Assert.Equal(other, store.Command);
    }

    /// <summary>Repair never creates an entry and never re-enables one the user turned off.</summary>
    [Fact]
    public void RepairRespectsMissingAndTurnedOffEntries()
    {
        var empty = new FakeStore();
        Assert.False(CreateService(empty, fileExists: _ => false).RepairIfMoved());
        Assert.Null(empty.Command);

        var turnedOff = new FakeStore { Command = AutostartCommand.Build(@"D:\Old\WindowsTools.App.exe"), Approved = false };
        Assert.False(CreateService(turnedOff, fileExists: _ => false).RepairIfMoved());
        Assert.False(turnedOff.Approved);
    }

    /// <summary>Quoted and unquoted commands, including paths with spaces, are parsed.</summary>
    [Theory]
    [InlineData("\"C:\\Program Files\\WT\\WindowsTools.App.exe\" --autostart", "C:\\Program Files\\WT\\WindowsTools.App.exe")]
    [InlineData("C:\\Tools\\WindowsTools.App.exe --autostart", "C:\\Tools\\WindowsTools.App.exe")]
    [InlineData("  \"C:\\a b\\x.exe\"", "C:\\a b\\x.exe")]
    public void ParsesExecutablePath(string command, string expected)
    {
        Assert.True(AutostartCommand.TryGetExecutablePath(command, out var path));
        Assert.Equal(expected, path);
    }

    /// <summary>Empty and broken commands are rejected.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\"")]
    [InlineData("\"\" --autostart")]
    public void RejectsBrokenCommands(string? command)
    {
        Assert.False(AutostartCommand.TryGetExecutablePath(command, out _));
    }

    /// <summary>The sign-in launch is recognised regardless of case.</summary>
    [Fact]
    public void DetectsAutostartLaunch()
    {
        Assert.True(AutostartCommand.IsAutostartLaunch(["app.exe", "--AUTOSTART"]));
        Assert.False(AutostartCommand.IsAutostartLaunch(["app.exe"]));
    }

    private static AutostartService CreateService(FakeStore store, Func<string, bool>? fileExists = null) =>
        new(store, TestAppPath, NullLogger<AutostartService>.Instance, fileExists ?? (_ => true));

    private sealed class FakeStore : IAutostartStore
    {
        public string? Command { get; set; }

        public bool Approved { get; set; } = true;

        public bool ThrowOnWrite { get; init; }

        public string? ReadCommand() => Command;

        public bool IsApprovedBySystem() => Approved;

        public void WriteCommand(string command)
        {
            if (ThrowOnWrite)
            {
                throw new UnauthorizedAccessException("Denied by policy.");
            }

            Command = command;
            Approved = true;
        }

        public void Delete()
        {
            Command = null;
            Approved = true;
        }
    }
}
