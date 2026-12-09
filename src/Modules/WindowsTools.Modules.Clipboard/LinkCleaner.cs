namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Strips known tracking query parameters (UTM, fbclid, gclid, etc.) from URLs.
/// </summary>
public static class LinkCleaner
{
    private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "utm_id",
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "mc_cid", "mc_eid",
        "yclid", "igshid", "_hsenc", "_hsmi", "ref_src", "ref_url",
    };

    /// <summary>
    /// Returns a cleaned URL with tracking parameters removed, or the original string if not an HTTP(S) URL.
    /// </summary>
    public static string CleanUrl(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Query))
        {
            return input;
        }

        var rawQuery = uri.Query.TrimStart('?');
        var kept = rawQuery
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair =>
            {
                var eqIndex = pair.IndexOf('=');
                var key = eqIndex >= 0 ? pair[..eqIndex] : pair;
                return !TrackingParams.Contains(Uri.UnescapeDataString(key));
            })
            .ToList();

        var builder = new UriBuilder(uri)
        {
            Query = kept.Count > 0 ? string.Join('&', kept) : string.Empty,
        };

        return builder.Uri.AbsoluteUri;
    }
}
