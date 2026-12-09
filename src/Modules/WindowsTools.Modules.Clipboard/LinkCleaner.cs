namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Strips known tracking query parameters (UTM, fbclid, gclid, etc.) from URLs.
/// </summary>
public static class LinkCleaner
{
    private static readonly HashSet<string> _trackingParams = new(StringComparer.OrdinalIgnoreCase)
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

        // Work on the original string: Uri.AbsoluteUri would percent-encode non-ASCII paths
        // (e.g. Cyrillic) and normalise other parts, changing a link the user only wanted cleaned.
        var fragmentIndex = input.IndexOf('#', StringComparison.Ordinal);
        var beforeFragment = fragmentIndex >= 0 ? input[..fragmentIndex] : input;
        var fragment = fragmentIndex >= 0 ? input[fragmentIndex..] : string.Empty;
        var queryIndex = beforeFragment.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex < 0)
        {
            return input;
        }

        var rawQuery = beforeFragment[(queryIndex + 1)..];
        var kept = rawQuery
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair =>
            {
                var eqIndex = pair.IndexOf('=');
                var key = eqIndex >= 0 ? pair[..eqIndex] : pair;
                return !_trackingParams.Contains(Uri.UnescapeDataString(key));
            })
            .ToList();

        var path = beforeFragment[..queryIndex];
        return kept.Count > 0
            ? path + "?" + string.Join('&', kept) + fragment
            : path + fragment;
    }
}
