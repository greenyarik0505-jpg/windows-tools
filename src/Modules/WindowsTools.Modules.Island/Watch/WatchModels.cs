namespace WindowsTools.Modules.Island.Watch;

/// <summary>Condition that causes Island Watch to surface an alert.</summary>
public enum WatchTriggerMode
{
    /// <summary>Triggers as soon as pixels inside the watched region change.</summary>
    AnyChange = 0,
    /// <summary>Triggers once pixels stop changing for the quiet delay.</summary>
    Settled = 1,
    /// <summary>Triggers when OCR detects target text in the watched region.</summary>
    TextAppears = 2
}

/// <summary>Normalized [0..1] crop region inside a captured window.</summary>
public sealed record WatchRegion(double XRatio, double YRatio, double WidthRatio, double HeightRatio)
{
    /// <summary>Entire client/window area.</summary>
    public static WatchRegion Full { get; } = new(0, 0, 1, 1);
}

/// <summary>Active watch session settings.</summary>
public sealed record WatchConfig(
    nint WindowHwnd,
    string WindowTitle,
    WatchTriggerMode Mode,
    string TargetText,
    WatchRegion Region,
    TimeSpan SettledDelay);

/// <summary>Candidate top-level window shown in the Watch picker.</summary>
public sealed record WatchCandidateWindow(nint Hwnd, string Title);

/// <summary>Pure frame hashing and trigger condition evaluator for Island Watch.</summary>
public sealed class WatchEvaluator
{
    private ulong? _lastHash;
    private DateTimeOffset _lastChangeUtc;
    private bool _settledArmed;

    /// <summary>Resets captured baseline state for a new watch session.</summary>
    public void Reset()
    {
        _lastHash = null;
        _settledArmed = false;
    }

    /// <summary>Evaluates BGRA frame bytes (and optional OCR text) against <paramref name="config"/>.</summary>
    public (bool Changed, bool Triggered) Evaluate(
        ReadOnlySpan<byte> bgraPixels,
        int width,
        int height,
        WatchConfig config,
        string? ocrText,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(config);
        var hash = ComputeRegionHash(bgraPixels, width, height, config.Region);
        if (_lastHash is null)
        {
            _lastHash = hash;
            _lastChangeUtc = utcNow;
            var initialHit = config.Mode == WatchTriggerMode.TextAppears && MatchesText(ocrText, config.TargetText);
            return (false, initialHit);
        }

        var changed = hash != _lastHash.Value;
        if (changed)
        {
            _lastHash = hash;
            _lastChangeUtc = utcNow;
            _settledArmed = true;
        }

        var triggered = config.Mode switch
        {
            WatchTriggerMode.AnyChange => changed,
            WatchTriggerMode.Settled => !changed && _settledArmed && (utcNow - _lastChangeUtc) >= config.SettledDelay,
            WatchTriggerMode.TextAppears => MatchesText(ocrText, config.TargetText),
            _ => false
        };

        if (triggered && config.Mode == WatchTriggerMode.Settled)
        {
            _settledArmed = false;
        }

        return (changed, triggered);
    }

    private static bool MatchesText(string? ocrText, string target) =>
        !string.IsNullOrWhiteSpace(target) &&
        !string.IsNullOrWhiteSpace(ocrText) &&
        ocrText.Contains(target.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static ulong ComputeRegionHash(ReadOnlySpan<byte> bgra, int width, int height, WatchRegion region)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) { return 0; }
        var x0 = Math.Clamp((int)(Math.Clamp(region.XRatio, 0, 0.95) * width), 0, width - 1);
        var y0 = Math.Clamp((int)(Math.Clamp(region.YRatio, 0, 0.95) * height), 0, height - 1);
        var rw = Math.Clamp((int)(Math.Clamp(region.WidthRatio, 0.05, 1) * width), 1, width - x0);
        var rh = Math.Clamp((int)(Math.Clamp(region.HeightRatio, 0.05, 1) * height), 1, height - y0);

        ulong h = 14695981039346656037UL;
        var stride = width * 4;
        var stepY = Math.Max(1, rh / 32);
        var stepX = Math.Max(1, rw / 32);
        for (var y = y0; y < y0 + rh; y += stepY)
        {
            var rowStart = y * stride;
            for (var x = x0; x < x0 + rw; x += stepX)
            {
                var idx = rowStart + (x * 4);
                h = (h ^ bgra[idx]) * 1099511628211UL;
                h = (h ^ bgra[idx + 1]) * 1099511628211UL;
                h = (h ^ bgra[idx + 2]) * 1099511628211UL;
            }
        }

        return h;
    }
}
