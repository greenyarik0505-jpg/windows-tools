using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Settings;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for schema versioning, migrations and safe handling of unreadable files in <see cref="FileSettingsStore"/>.
/// All files live in a per-test temporary folder, never in the real %AppData%.
/// </summary>
public sealed class SettingsVersioningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WindowsToolsSettingsTests", Guid.NewGuid().ToString("N"));

    /// <summary>A v1 file is upgraded by the registered step, deserialized and written back as v2.</summary>
    [Fact]
    public async Task MigratesV1ToV2AndPersistsTheResult()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "demo.json"), "{ \"SchemaVersion\": 1, \"Name\": \"Old\" }");
        using var store = CreateStore(new RenameNameToTitle());

        var loaded = await store.LoadAsync("demo", new DemoV2());

        Assert.Equal("Old", loaded.Title);
        Assert.Equal(2, loaded.SchemaVersion);
        var onDisk = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_dir, "demo.json")))!.AsObject();
        Assert.Equal(2, (int)onDisk["SchemaVersion"]!);
        Assert.Equal("Old", (string)onDisk["Title"]!);
        Assert.False(onDisk.ContainsKey("Name"));
    }

    /// <summary>A file without SchemaVersion is treated as version 1.</summary>
    [Fact]
    public async Task FileWithoutVersionIsTreatedAsV1()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "demo.json"), "{ \"Name\": \"Legacy\" }");
        using var store = CreateStore(new RenameNameToTitle());

        var loaded = await store.LoadAsync("demo", new DemoV2());

        Assert.Equal("Legacy", loaded.Title);
    }

    /// <summary>Without a migration path the defaults are used and the original file is kept as a backup.</summary>
    [Fact]
    public async Task MissingMigrationReturnsDefaultsAndKeepsBackup()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "demo.json"), "{ \"SchemaVersion\": 1, \"Name\": \"Old\" }");
        using var store = CreateStore();

        var loaded = await store.LoadAsync("demo", new DemoV2 { Title = "Default" });

        Assert.Equal("Default", loaded.Title);
        Assert.Single(Directory.GetFiles(_dir, "demo.unreadable-*.json"));
    }

    /// <summary>A corrupt file falls back to defaults and is backed up before any save can overwrite it.</summary>
    [Fact]
    public async Task CorruptFileFallsBackAndIsBackedUp()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "demo.json"), "{ not json");
        using var store = CreateStore();

        var loaded = await store.LoadAsync("demo", new DemoV2 { Title = "Default" });
        await store.SaveAsync("demo", new DemoV2 { Title = "New" });

        Assert.Equal("Default", loaded.Title);
        var backup = Assert.Single(Directory.GetFiles(_dir, "demo.unreadable-*.json"));
        Assert.Equal("{ not json", await File.ReadAllTextAsync(backup));
    }

    /// <summary>A file from a newer release is read best-effort and not rewritten.</summary>
    [Fact]
    public async Task NewerSchemaIsReadWithoutRewriting()
    {
        Directory.CreateDirectory(_dir);
        const string json = "{ \"SchemaVersion\": 9, \"Title\": \"Future\", \"Extra\": true }";
        await File.WriteAllTextAsync(Path.Combine(_dir, "demo.json"), json);
        using var store = CreateStore();

        var loaded = await store.LoadAsync("demo", new DemoV2());

        Assert.Equal("Future", loaded.Title);
        Assert.Equal(json, await File.ReadAllTextAsync(Path.Combine(_dir, "demo.json")));
    }

    /// <summary>Concurrent saves of one section always leave a complete, parseable file and no temp files.</summary>
    [Fact]
    public async Task ParallelSavesLeaveAValidFile()
    {
        using var store = CreateStore();

        await Task.WhenAll(Enumerable.Range(0, 40).Select(i =>
            Task.Run(() => store.SaveAsync("demo", new DemoV2 { Title = $"T{i}" }))));

        var loaded = await store.LoadAsync("demo", new DemoV2 { Title = "Default" });
        Assert.StartsWith("T", loaded.Title, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_dir, "demo.unreadable-*.json"));
    }

    /// <summary>Two steps for the same section and version are a programming error.</summary>
    [Fact]
    public void DuplicateMigrationIsRejected()
    {
        Assert.Throws<ArgumentException>(() => CreateStore(new RenameNameToTitle(), new RenameNameToTitle()));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private FileSettingsStore CreateStore(params ISettingsMigration[] migrations) =>
        new(_dir, NullLogger<FileSettingsStore>.Instance, migrations);

    private sealed class DemoV2 : IVersionedSettings
    {
        public int SchemaVersion { get; set; } = 2;

        public string Title { get; set; } = string.Empty;
    }

    private sealed class RenameNameToTitle : ISettingsMigration
    {
        public string SectionId => "demo";

        public int FromVersion => 1;

        public void Migrate(JsonObject section)
        {
            section["Title"] = section["Name"]?.DeepClone();
            section.Remove("Name");
        }
    }
}
