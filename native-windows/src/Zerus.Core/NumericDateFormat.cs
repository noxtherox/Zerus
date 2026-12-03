using System.Globalization;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>
/// Port of <c>MacNumericDateFormat</c> (native-macos/Sources/MacDateFormat.swift).
/// Presentation only: vault dates remain ISO calendar days or timestamp
/// strings. A format is one of "DD/MM/YYYY", "MM/DD/YYYY", "YYYY-MM-DD" or
/// "DD.MM.YYYY"; anything else reads as "DD/MM/YYYY".
/// </summary>
public static partial class NumericDateFormat
{
    public static readonly IReadOnlyList<string> Formats = ["DD/MM/YYYY", "MM/DD/YYYY", "YYYY-MM-DD", "DD.MM.YYYY"];

    public static string Validated(string? format) => format is not null && Formats.Contains(format) ? format : Formats[0];

    /// <summary>A real Gregorian calendar day spelled <c>YYYY-MM-DD</c> (2026-02-30 is not one).</summary>
    public static bool IsDay(string value)
    {
        if (!IsoDay().IsMatch(value)) return false;
        var year = int.Parse(value.AsSpan(0, 4), CultureInfo.InvariantCulture);
        var month = int.Parse(value.AsSpan(5, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(value.AsSpan(8, 2), CultureInfo.InvariantCulture);
        if (month is < 1 or > 12) return false;
        var leap = year % 400 == 0 || (year % 4 == 0 && year % 100 != 0);
        int[] days = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
        return day >= 1 && day <= days[month - 1];
    }

    /// <summary>A calendar day in <paramref name="format"/>; anything else unchanged.</summary>
    public static string CalendarDay(string value, string format)
    {
        if (!IsDay(value)) return value;
        return Validated(format).Replace("YYYY", value[..4], StringComparison.Ordinal)
            .Replace("MM", value[5..7], StringComparison.Ordinal)
            .Replace("DD", value[8..10], StringComparison.Ordinal);
    }

    /// <summary><c>localDay</c>: the local calendar day of an ISO day or
    /// timestamp, or null. Timestamps with an offset are converted to
    /// <paramref name="timeZone"/>; offset-free ones spell local wall time.</summary>
    public static string? LocalDay(string value, TimeZoneInfo? timeZone = null)
    {
        if (IsDay(value)) return value;
        if (!Timestamp().IsMatch(value)) return null;
        var expanded = ShortOffsetTime().Replace(value, "T$1:00$2");
        if (InternetDate().IsMatch(expanded)
            && DateTimeOffset.TryParse(expanded, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return Day(TimeZoneInfo.ConvertTime(time, timeZone ?? TimeZoneInfo.Local));
        }
        return WallTime().IsMatch(value) && IsDay(value[..10]) ? value[..10] : null;
    }

    /// <summary><c>display(_:)</c>: an ISO day or timestamp as a local day in
    /// <paramref name="format"/>; anything else (2026-02-30, free text) unchanged.</summary>
    public static string Display(string value, string format, TimeZoneInfo? timeZone = null) =>
        LocalDay(value, timeZone) is { } day ? CalendarDay(day, format) : value;

    /// <summary><c>parse(_:)</c>: typed text in <paramref name="format"/> as an
    /// ISO day, "" for empty text, or null when it isn't a real date.</summary>
    public static string? Parse(string text, string format)
    {
        format = Validated(format);
        text = text.Trim();
        if (text.Length == 0) return string.Empty;
        var separator = format.Contains('/', StringComparison.Ordinal) ? '/' : format.Contains('.', StringComparison.Ordinal) ? '.' : '-';
        var tokens = format.Split(separator);
        var parts = text.Split(separator);
        if (parts.Length != 3) return null;
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < tokens.Length; index++)
        {
            var pattern = tokens[index] == "YYYY" ? YearToken() : DayToken();
            if (!pattern.IsMatch(parts[index])) return null;
            values[tokens[index]] = int.Parse(parts[index], CultureInfo.InvariantCulture);
        }
        var value = string.Create(CultureInfo.InvariantCulture, $"{values["YYYY"]:0000}-{values["MM"]:00}-{values["DD"]:00}");
        return IsDay(value) ? value : null;
    }

    private static string Day(DateTimeOffset time) => time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex IsoDay();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}T")]
    private static partial Regex Timestamp();

    [GeneratedRegex("T([0-9]{2}:[0-9]{2})(Z|[+-][0-9]{2}:[0-9]{2})$")]
    private static partial Regex ShortOffsetTime();

    /// <summary>ISO8601DateFormatter's internet date-time, with or without fractional seconds.</summary>
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})$")]
    private static partial Regex InternetDate();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9](?::[0-5][0-9](?:\.[0-9]{1,9})?)?$")]
    private static partial Regex WallTime();

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex YearToken();

    [GeneratedRegex("^[0-9]{1,2}$")]
    private static partial Regex DayToken();
}
