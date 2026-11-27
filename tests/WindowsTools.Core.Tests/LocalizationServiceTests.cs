using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Unit tests for <see cref="LocalizationService"/> and <c>.resw</c> key parity.
/// </summary>
public sealed class LocalizationServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly FileSettingsStore _settingsStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalizationServiceTests"/> class.
    /// </summary>
    public LocalizationServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wt-loc-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _settingsStore = new FileSettingsStore(_tempDir, NullLogger<FileSettingsStore>.Instance);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// Verifies that setting language persists across instances and raises <see cref="ILocalizationService.LanguageChanged"/>.
    /// </summary>
    [Fact]
    public async Task SetLanguageAsyncPersistsAndRaisesEvent()
    {
        var service = new LocalizationService(_settingsStore, () => CultureInfo.GetCultureInfo("en-US"));
        var eventCount = 0;
        service.LanguageChanged += (_, _) => eventCount++;

        await service.SetLanguageAsync(AppLanguage.UkUa);

        Assert.Equal(AppLanguage.UkUa, service.CurrentLanguage);
        Assert.Equal("uk-UA", service.EffectiveCultureName);
        Assert.Equal(1, eventCount);

        var reloaded = new LocalizationService(_settingsStore, () => CultureInfo.GetCultureInfo("en-US"));
        await reloaded.InitializeAsync();
        Assert.Equal(AppLanguage.UkUa, reloaded.CurrentLanguage);
        Assert.Equal("uk-UA", reloaded.EffectiveCultureName);
    }

    /// <summary>
    /// Verifies that missing <c>uk-UA</c> keys fall back to <c>en-US</c>.
    /// </summary>
    [Fact]
    public async Task GetStringFallsBackToEnUsWhenUkUaTranslationMissing()
    {
        var enDir = Path.Combine(_tempDir, "Strings", "en-US");
        var ukDir = Path.Combine(_tempDir, "Strings", "uk-UA");
        Directory.CreateDirectory(enDir);
        Directory.CreateDirectory(ukDir);

        File.WriteAllText(
            Path.Combine(enDir, "Resources.resw"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <data name="OnlyEnglish" xml:space="preserve"><value>English fallback</value></data>
              <data name="Greeting" xml:space="preserve"><value>Hello, {0}</value></data>
            </root>
            """,
            Encoding.UTF8);

        File.WriteAllText(
            Path.Combine(ukDir, "Resources.resw"),
            """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <data name="Greeting" xml:space="preserve"><value>Привіт, {0}</value></data>
            </root>
            """,
            Encoding.UTF8);

        var service = new LocalizationService(_settingsStore, () => CultureInfo.GetCultureInfo("uk-UA"));
        service.RegisterProvider(new ReswStringResourceProvider("test", _tempDir));
        await service.InitializeAsync();

        Assert.Equal("uk-UA", service.EffectiveCultureName);
        Assert.Equal("English fallback", service.GetString("test", "OnlyEnglish"));
        Assert.Equal("Привіт, світ", service.GetString("test", "Greeting", "світ"));
    }

    /// <summary>
    /// Verifies that all <c>en-US</c> and <c>uk-UA</c> <c>.resw</c> files contain identical key sets.
    /// </summary>
    [Fact]
    public void AllReswFilesHaveMatchingKeysBetweenEnUsAndUkUa()
    {
        var repoRoot = FindRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var enFiles = Directory.GetFiles(srcDir, "Resources.resw", SearchOption.AllDirectories)
            .Where(p => p.Contains($"{Path.DirectorySeparatorChar}en-US{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(enFiles);

        foreach (var enPath in enFiles)
        {
            var ukPath = enPath.Replace(
                $"{Path.DirectorySeparatorChar}en-US{Path.DirectorySeparatorChar}",
                $"{Path.DirectorySeparatorChar}uk-UA{Path.DirectorySeparatorChar}",
                StringComparison.OrdinalIgnoreCase);

            Assert.True(File.Exists(ukPath), $"Missing uk-UA resource file for {enPath}");

            var enKeys = ReadKeys(enPath);
            var ukKeys = ReadKeys(ukPath);

            Assert.Equal(enKeys, ukKeys);
        }
    }

    private static HashSet<string> ReadKeys(string path)
    {
        var doc = XDocument.Load(path);
        return doc.Root?
            .Elements("data")
            .Select(e => e.Attribute("name")?.Value)
            .Where(static name => !string.IsNullOrEmpty(name))
            .Select(static name => name!)
            .ToHashSet(StringComparer.Ordinal) ?? [];
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindowsTools.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root.");
    }
}
