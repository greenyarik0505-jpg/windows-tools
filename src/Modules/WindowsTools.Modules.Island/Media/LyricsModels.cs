using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WindowsTools.Modules.Island.Media;

/// <summary>Persisted toggle settings for synced song lyrics (disabled by default).</summary>
public sealed class LyricsSettings
{
    /// <summary>Gets or sets whether external lyrics lookup and local caching are enabled.</summary>
    public bool Enabled { get; set; }
}

/// <summary>Single timestamped lyric line from an LRC file.</summary>
public sealed record LyricLine(TimeSpan Timestamp, string Text);

/// <summary>Parsed synced/plain lyrics for a track.</summary>
public sealed record TrackLyrics(string CacheKey, IReadOnlyList<LyricLine> SyncedLines, string? PlainText)
{
    /// <summary>Returns the currently active line for <paramref name="position"/>, or empty when unavailable.</summary>
    public string GetActiveLine(TimeSpan position)
    {
        if (SyncedLines.Count > 0)
        {
            LyricLine? current = null;
            foreach (var line in SyncedLines)
            {
                if (line.Timestamp <= position) { current = line; }
                else { break; }
            }

            if (current is not null) { return current.Text; }
        }

        return string.Empty;
    }
}

/// <summary>External lyrics lookup contract called only when explicitly enabled by the user.</summary>
public interface ILyricsProvider
{
    /// <summary>Attempts to fetch lyrics for the specified track, returning <see langword="null"/> when unavailable.</summary>
    Task<TrackLyrics?> FetchAsync(string artist, string title, TimeSpan duration, CancellationToken ct);
}

/// <summary>Parses standard LRC synced lyric timestamps and builds normalized cache keys.</summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"^\[(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?\](.*)$")]
    private static partial Regex LineRegex();

    /// <summary>Computes a deterministic ASCII cache key from artist and track title.</summary>
    public static string BuildCacheKey(string artist, string title)
    {
        var normalized = $"{artist.Trim().ToLowerInvariant()}|{title.Trim().ToLowerInvariant()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash)[..24];
    }

    /// <summary>Parses LRC text into ordered timestamped lines.</summary>
    public static IReadOnlyList<LyricLine> Parse(string? lrcContent)
    {
        if (string.IsNullOrWhiteSpace(lrcContent)) { return []; }

        var list = new List<LyricLine>();
        foreach (var raw in lrcContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = LineRegex().Match(raw.Trim());
            if (!match.Success) { continue; }
            var text = match.Groups[4].Value.Trim();
            if (string.IsNullOrEmpty(text)) { continue; }

            var mins = int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
            var secs = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
            var frac = match.Groups[3].ValueSpan;
            var ms = frac.Length switch
            {
                1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                3 => int.Parse(frac, CultureInfo.InvariantCulture),
                _ => 0
            };
            list.Add(new LyricLine(new TimeSpan(0, 0, mins, secs, ms), text));
        }

        return list.OrderBy(l => l.Timestamp).ToList();
    }
}

/// <summary>Stores fetched lyrics locally under AppData so cached tracks load offline.</summary>
internal sealed class LocalLyricsCache
{
    private readonly string _directory;

    public LocalLyricsCache(string? directory = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsTools",
            "LyricsCache");
    }

    public async Task<TrackLyrics?> TryGetAsync(string key, CancellationToken ct)
    {
        var path = Path.Combine(_directory, $"{key}.json");
        if (!File.Exists(path)) { return null; }
        try
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<TrackLyrics>(json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public async Task SaveAsync(TrackLyrics lyrics, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, $"{lyrics.CacheKey}.json");
            var json = JsonSerializer.Serialize(lyrics);
            await File.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Cache writes are best-effort. */ }
    }
}

/// <summary>Queries the public keyless LRCLIB JSON API cleanly when explicitly enabled.</summary>
internal sealed class LrclibLyricsProvider : ILyricsProvider, IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public LrclibLyricsProvider() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsTools/1.0");

    public async Task<TrackLyrics?> FetchAsync(string artist, string title, TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title)) { return null; }
        var key = LrcParser.BuildCacheKey(artist, title);
        var url = string.Create(
            CultureInfo.InvariantCulture,
            $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}");
        if (duration > TimeSpan.Zero)
        {
            url += string.Create(CultureInfo.InvariantCulture, $"&duration={(int)duration.TotalSeconds}");
        }

        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) { return null; }
            var dto = await resp.Content.ReadFromJsonAsync<LrclibResponse>(ct).ConfigureAwait(false);
            if (dto is null) { return null; }

            var parsed = LrcParser.Parse(dto.SyncedLyrics);
            return parsed.Count == 0 && string.IsNullOrWhiteSpace(dto.PlainLyrics)
                ? null
                : new TrackLyrics(key, parsed, dto.PlainLyrics);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public void Dispose() => _http.Dispose();

    private sealed record LrclibResponse(string? SyncedLyrics, string? PlainLyrics);
}
