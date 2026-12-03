using System.Collections.Concurrent;
using System.Reflection;
using System.Xml.Linq;

namespace WindowsTools.Core.Localization;

/// <summary>
/// Loads localized strings from <c>.resw</c> files on disk or embedded assembly resources.
/// </summary>
public sealed class ReswStringResourceProvider : IStringResourceProvider
{
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, Stream?> _streamOpener;

    /// <summary>
    /// Initializes a provider that reads <c>Strings/&lt;culture&gt;/Resources.resw</c> from a base directory.
    /// </summary>
    /// <param name="scope">Scope identifier (e.g. <c>app</c> or module id).</param>
    /// <param name="baseDirectory">Directory containing the <c>Strings</c> folder.</param>
    public ReswStringResourceProvider(string scope, string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);

        Scope = scope;
        _streamOpener = culture =>
        {
            var path = Path.Combine(baseDirectory, "Strings", culture, "Resources.resw");
            return File.Exists(path) ? File.OpenRead(path) : null;
        };
    }

    /// <summary>
    /// Initializes a provider that reads embedded <c>.resw</c> resources from an assembly.
    /// </summary>
    /// <param name="scope">Scope identifier (e.g. <c>app</c> or module id).</param>
    /// <param name="assembly">Assembly containing embedded <c>.resw</c> resources.</param>
    /// <param name="resourcePrefix">Namespace prefix before <c>Strings.&lt;culture&gt;.Resources.resw</c>.</param>
    public ReswStringResourceProvider(string scope, Assembly assembly, string resourcePrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourcePrefix);

        Scope = scope;
        _streamOpener = culture =>
        {
            var normalizedCulture = culture.Replace('-', '_');
            var candidates = new[]
            {
                $"{resourcePrefix}.Strings.{culture}.Resources.resw",
                $"{resourcePrefix}.Strings.{normalizedCulture}.Resources.resw"
            };

            foreach (var name in candidates)
            {
                var stream = assembly.GetManifestResourceStream(name);
                if (stream is not null)
                {
                    return stream;
                }
            }

            var suffix = $".Strings.{culture}.Resources.resw";
            var match = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            return match is not null ? assembly.GetManifestResourceStream(match) : null;
        };
    }

    /// <inheritdoc />
    public string Scope { get; }

    /// <inheritdoc />
    public string? TryGetString(string key, string cultureName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(cultureName);

        var map = _cache.GetOrAdd(cultureName, LoadCultureMap);
        return map.TryGetValue(key, out var value) ? value : null;
    }

    /// <summary>
    /// Parses all <c>&lt;data name="..."&gt;&lt;value&gt;...&lt;/value&gt;&lt;/data&gt;</c> entries from a <c>.resw</c> stream.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseResw(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var doc = XDocument.Load(stream);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.Root is null)
        {
            return result;
        }

        foreach (var data in doc.Root.Elements("data"))
        {
            var name = data.Attribute("name")?.Value;
            var value = data.Element("value")?.Value;
            if (!string.IsNullOrEmpty(name) && value is not null)
            {
                result[name] = value;
            }
        }

        return result;
    }

    private IReadOnlyDictionary<string, string> LoadCultureMap(string cultureName)
    {
        using var stream = _streamOpener(cultureName);
        return stream is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : ParseResw(stream);
    }
}
