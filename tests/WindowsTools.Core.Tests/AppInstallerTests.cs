using WindowsTools.Core.Installing;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>Tests non-admin per-user install, ARP registration, and uninstall settings choice.</summary>
public sealed class AppInstallerTests
{
    /// <summary>Verifies installing copies binaries, registers ARP + shortcut, and uninstall can preserve settings.</summary>
    [Fact]
    public async Task InstallsToUserProfileAndPreservesSettingsOnUninstall()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wt-inst-{Guid.NewGuid():N}");
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        var data = Path.Combine(root, "data");
        var local = Path.Combine(root, "local");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(local);
        await File.WriteAllTextAsync(Path.Combine(src, "WindowsTools.App.exe"), "bin");
        await File.WriteAllTextAsync(Path.Combine(data, "settings.json"), "{}");

        var paths = new InstallPaths(dst, data, local, Path.Combine(root, "Start.lnk"), Path.Combine(root, "Desktop.lnk"));
        var store = new FakeInstallStore();
        var service = new AppInstallerService(store);

        var installedExe = await service.InstallAsync(src, "WindowsTools.App.exe", "1.2.3", paths);
        Assert.True(File.Exists(installedExe));
        Assert.True(service.IsInstalled(paths));
        Assert.Contains(paths.StartMenuShortcutPath, store.Shortcuts);
        Assert.Contains(paths.DesktopShortcutPath, store.Shortcuts);
        Assert.NotNull(store.Entry);
        Assert.Contains("--uninstall", store.Entry.UninstallCommand, StringComparison.Ordinal);

        await service.UninstallAsync(paths, keepSettings: true);
        Assert.False(service.IsInstalled(paths));
        Assert.Empty(store.Shortcuts);
        Assert.Null(store.Entry);
        Assert.True(File.Exists(Path.Combine(data, "settings.json")));

        var noDesktopExe = await service.InstallAsync(src, "WindowsTools.App.exe", "1.2.3", paths, createDesktopShortcut: false);
        Assert.True(File.Exists(noDesktopExe));
        Assert.Contains(paths.StartMenuShortcutPath, store.Shortcuts);
        Assert.DoesNotContain(paths.DesktopShortcutPath, store.Shortcuts);

        Directory.Delete(root, recursive: true);
    }

    /// <summary>Verifies uninstall removes data directories when keepSettings is false and parses CLI flags cleanly.</summary>
    [Fact]
    public async Task UninstallErasesSettingsWhenRequestedAndParsesCli()
    {
        var parsed = InstallCliParser.Parse(["WindowsTools.App.exe", "--uninstall", "--wipe-settings"]);
        Assert.Equal(InstallCliMode.Uninstall, parsed.Mode);
        Assert.False(parsed.KeepSettings);

        var root = Path.Combine(Path.GetTempPath(), $"wt-wipe-{Guid.NewGuid():N}");
        var dst = Path.Combine(root, "dst");
        var data = Path.Combine(root, "data");
        var local = Path.Combine(root, "local");
        Directory.CreateDirectory(dst);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(local);
        await File.WriteAllTextAsync(Path.Combine(data, "settings.json"), "{}");

        var paths = new InstallPaths(dst, data, local, Path.Combine(root, "Start.lnk"), Path.Combine(root, "Desktop.lnk"));
        var store = new FakeInstallStore();
        var service = new AppInstallerService(store);
        await service.UninstallAsync(paths, keepSettings: false);

        Assert.False(Directory.Exists(data));
        Assert.False(Directory.Exists(local));
        Assert.False(Directory.Exists(dst));

        Directory.Delete(root, recursive: true);
    }

    private sealed class FakeInstallStore : IInstallRegistrationStore
    {
        public InstallEntryMetadata? Entry { get; private set; }
        public HashSet<string> Shortcuts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void WriteUninstallEntry(InstallEntryMetadata entry) => Entry = entry;
        public void DeleteUninstallEntry() => Entry = null;
        public bool IsRegistered(string installDirectory) => Entry is not null;
        public void CreateShortcut(string shortcutPath, string targetExePath, string description) => Shortcuts.Add(shortcutPath);
        public void RemoveShortcut(string shortcutPath) => Shortcuts.Remove(shortcutPath);
    }
}
