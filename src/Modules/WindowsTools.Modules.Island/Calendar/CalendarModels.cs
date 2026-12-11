using System.Globalization;
using System.Text;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Calendar;

/// <summary>Persisted settings for Island calendar reminders.</summary>
public sealed class CalendarSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Minutes before meeting start to surface the event in collapsed Island.</summary>
    public int LeadMinutes { get; set; } = 15;

    /// <summary>Optional path to a local .ics calendar file.</summary>
    public string? IcsFilePath { get; set; }
}

/// <summary>Normalized upcoming calendar appointment.</summary>
public sealed record CalendarEventItem(
    string Id,
    string Title,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool IsAllDay,
    string? Location = null);

/// <summary>Single cell inside a 6x7 Monday-first month grid.</summary>
public sealed record CalendarMonthCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool HasEvents);

/// <summary>Month grid builder, upcoming event window selector, and lightweight RFC 5545 .ics parser.</summary>
public static class CalendarCalculator
{
    /// <summary>Builds a 42-cell (6 weeks x 7 days, Monday-first) grid for the specified month.</summary>
    public static CalendarMonthCell[] BuildMonthGrid(
        int year,
        int month,
        DateOnly today,
        IReadOnlySet<DateOnly>? eventDates = null)
    {
        var firstOfMonth = new DateOnly(year, month, 1);
        var offsetToMonday = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        var cursor = firstOfMonth.AddDays(-offsetToMonday);
        var cells = new CalendarMonthCell[42];

        for (var i = 0; i < 42; i++)
        {
            var hasEvent = eventDates is not null && eventDates.Contains(cursor);
            cells[i] = new CalendarMonthCell(cursor, cursor.Month == month && cursor.Year == year, cursor == today, hasEvent);
            cursor = cursor.AddDays(1);
        }

        return cells;
    }

    /// <summary>Selects the nearest non-all-day meeting within <paramref name="leadWindow"/> before start or currently ongoing.</summary>
    public static CalendarEventItem? SelectActiveEvent(
        IReadOnlyList<CalendarEventItem> events,
        DateTimeOffset now,
        TimeSpan leadWindow)
    {
        CalendarEventItem? best = null;
        foreach (var ev in events)
        {
            if (ev.IsAllDay || ev.EndTime <= now)
            {
                continue;
            }

            if (now >= ev.StartTime - leadWindow &&
                (best is null || ev.StartTime < best.StartTime))
            {
                best = ev;
            }
        }

        return best;
    }

    /// <summary>Parses non-recurring VEVENT entries from RFC 5545 .ics text within the given window.</summary>
    public static IReadOnlyList<CalendarEventItem> ParseIcs(string? content, DateTimeOffset rangeStart, DateTimeOffset rangeEnd)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        // Unfold RFC 5545 continuation lines (CRLF + space/tab).
        var unfolded = content.Replace("\r\n ", string.Empty, StringComparison.Ordinal)
            .Replace("\r\n\t", string.Empty, StringComparison.Ordinal)
            .Replace("\n ", string.Empty, StringComparison.Ordinal)
            .Replace("\n\t", string.Empty, StringComparison.Ordinal);

        var results = new List<CalendarEventItem>();
        var inEvent = false;
        string? uid = null;
        string? summary = null;
        string? location = null;
        DateTimeOffset? start = null;
        DateTimeOffset? end = null;
        var isAllDay = false;

        foreach (var rawLine in unfolded.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (string.Equals(line, "BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true;
                uid = null;
                summary = null;
                location = null;
                start = null;
                end = null;
                isAllDay = false;
                continue;
            }

            if (string.Equals(line, "END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && start is DateTimeOffset s && !string.IsNullOrWhiteSpace(summary))
                {
                    var effectiveEnd = end ?? (isAllDay ? s.AddDays(1) : s.AddHours(1));
                    if (effectiveEnd > rangeStart && s < rangeEnd)
                    {
                        results.Add(new CalendarEventItem(
                            uid ?? Guid.NewGuid().ToString("N"),
                            UnescapeIcsText(summary),
                            s,
                            effectiveEnd,
                            isAllDay,
                            string.IsNullOrWhiteSpace(location) ? null : UnescapeIcsText(location)));
                    }
                }

                inEvent = false;
                continue;
            }

            if (!inEvent)
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var propKey = line[..colon];
            var semi = propKey.IndexOf(';', StringComparison.Ordinal);
            var name = semi >= 0 ? propKey[..semi] : propKey;
            var value = line[(colon + 1)..];

            if (name.Equals("UID", StringComparison.OrdinalIgnoreCase)) { uid = value; }
            else if (name.Equals("SUMMARY", StringComparison.OrdinalIgnoreCase)) { summary = value; }
            else if (name.Equals("LOCATION", StringComparison.OrdinalIgnoreCase)) { location = value; }
            else if (name.Equals("DTSTART", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseIcsDate(value, out var parsed, out var allDay))
                {
                    start = parsed;
                    isAllDay = allDay;
                }
            }
            else if (name.Equals("DTEND", StringComparison.OrdinalIgnoreCase) &&
                     TryParseIcsDate(value, out var parsedEnd, out _))
            {
                end = parsedEnd;
            }
        }

        return [.. results.OrderBy(e => e.StartTime)];
    }

    private static bool TryParseIcsDate(string value, out DateTimeOffset result, out bool isAllDay)
    {
        isAllDay = false;
        if (value.Length == 8 && DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            isAllDay = true;
            result = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return true;
        }

        if (value.EndsWith('Z') &&
            DateTimeOffset.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result))
        {
            return true;
        }

        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            result = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            return true;
        }

        result = default;
        return false;
    }

    private static string UnescapeIcsText(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                sb.Append(text[i] switch { 'n' or 'N' => ' ', _ => text[i] });
            }
            else
            {
                sb.Append(text[i]);
            }
        }

        return sb.ToString();
    }
}
