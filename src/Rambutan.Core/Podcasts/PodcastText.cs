using System.Globalization;

namespace Rambutan.Core.Podcasts;

/// <summary>A feed's dates and lengths, as feeds really write them.</summary>
public static class PodcastText
{
    private static readonly char[] Separators = [' ', ',', '\t', '\n', '\r'];
    private static readonly string[] Months =
        ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>RFC 822 with the mistakes feeds make (a wrong or full weekday, a full
    /// month name, no seconds, no zone, a two-digit year), or ISO 8601. Null when no
    /// date can be made of it.</summary>
    public static DateTimeOffset? Date(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100)
            return null;

        int? day = null, year = null, month = null;
        var time = TimeSpan.Zero;
        var offset = TimeSpan.Zero;
        var hasTime = false;
        var afternoon = false;
        foreach (var part in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Contains(':') && !hasTime && ClockTime(part) is { } clock)
            {
                time = clock;
                hasTime = true;
            }
            else if (month is null && MonthOf(part) is { } named)
            {
                month = named;
            }
            else if ((!hasTime || year is null) && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (day is null && number is >= 1 and <= 31)
                    day = number;
                else
                    year ??= part.Length <= 2 ? number + (number < 70 ? 2000 : 1900) : number;
            }
            else if (part.Equals("PM", StringComparison.OrdinalIgnoreCase))
            {
                afternoon = true;
            }
            else if (hasTime && Zone(part) is { } zone)
            {
                offset = zone;
            }
        }

        if (month is null || day is null || year is null)
        {
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var iso) && Plausible(iso.Year)
                ? iso
                : null;
        }
        if (!Plausible(year.Value) || day > DateTime.DaysInMonth(year.Value, month.Value))
            return null;
        if (afternoon && time.Hours < 12)
            time += TimeSpan.FromHours(12);
        return new DateTimeOffset(new DateTime(year.Value, month.Value, day.Value) + time, offset);
    }

    // Before podcasts, or a typo that would hold the top of every list.
    private static bool Plausible(int year) => year is >= 1990 and < 2100;

    private static int? MonthOf(string part)
    {
        if (part.Length < 3 || !char.IsAsciiLetter(part[0]))
            return null;
        var index = Array.FindIndex(Months, m => part.StartsWith(m, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : index + 1;
    }

    private static TimeSpan? ClockTime(string part)
    {
        var fields = part.Split(':');
        if (fields.Length is < 2 or > 3)
            return null;
        Span<int> values = stackalloc int[3];
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (i == 2 && field.IndexOf('.') is >= 0 and var dot)
                field = field[..dot];
            if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                return null;
        }
        // 24:00 and a leap second are real; both mean the moment after.
        return values[0] <= 24 && values[1] < 60 && values[2] <= 60
            ? new TimeSpan(values[0], values[1], values[2])
            : null;
    }

    private static TimeSpan? Zone(string part)
    {
        if (part.Length > 3 && (part.StartsWith("GMT", StringComparison.OrdinalIgnoreCase) ||
            part.StartsWith("UTC", StringComparison.OrdinalIgnoreCase)))
        {
            part = part[3..];
        }
        if (part[0] is '+' or '-')
        {
            var digits = part[1..].Replace(":", "", StringComparison.Ordinal);
            if (digits.Length is not (2 or 4) || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                return null;
            var (hours, minutes) = digits.Length == 2 ? (value, 0) : (value / 100, value % 100);
            if (hours > 14 || minutes >= 60 || (hours == 14 && minutes > 0))
                return null;
            var offset = new TimeSpan(hours, minutes, 0);
            return part[0] == '-' ? -offset : offset;
        }
        return part.ToUpperInvariant() switch
        {
            "EDT" => TimeSpan.FromHours(-4),
            "EST" or "CDT" => TimeSpan.FromHours(-5),
            "CST" or "MDT" => TimeSpan.FromHours(-6),
            "MST" or "PDT" => TimeSpan.FromHours(-7),
            "PST" => TimeSpan.FromHours(-8),
            "CET" => TimeSpan.FromHours(1),
            "CEST" => TimeSpan.FromHours(2),
            "BST" => TimeSpan.FromHours(1),
            _ => null,
        };
    }

    /// <summary><c>itunes:duration</c>: seconds, or <c>mm:ss</c>, or <c>hh:mm:ss</c>.
    /// Null for anything else and for zero, which feeds write for "not known".</summary>
    public static TimeSpan? Length(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32)
            return null;
        var fields = text.Trim().Split(':');
        if (fields.Length > 3)
            return null;
        double seconds = 0;
        foreach (var field in fields)
        {
            if (!double.TryParse(field, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                    CultureInfo.InvariantCulture, out var value))
                return null;
            seconds = seconds * 60 + value;
        }
        return seconds is > 0 and < 1000 * 3600 ? TimeSpan.FromSeconds(Math.Round(seconds)) : null;
    }
}
