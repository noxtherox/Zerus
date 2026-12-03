using System.Globalization;
using System.Text.RegularExpressions;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>
/// Dates shown with Settings › General › Date format (macOS
/// <c>MacNumericDateFormat</c>). Presentation only: vault dates stay ISO
/// calendar days or timestamps.
/// </summary>
internal static partial class DateDisplay
{
    /// <summary>The chosen format, or DD/MM/YYYY when the stored one is unknown.</summary>
    public static string Format => AppSettings.DateFormats.Contains(AppSettings.Current.DateFormat) ? AppSettings.Current.DateFormat : AppSettings.DateFormats[0];

    /// <summary>A local calendar day in the chosen format.</summary>
    public static string Day(DateTimeOffset time) =>
        PropertyEditing.FormatDay(time.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Format);

    public static string Day(DateTime time) => Day(new DateTimeOffset(time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Local) : time));

    /// <summary>Day and short local time, e.g. "31/12/2026 14:05".</summary>
    public static string DayTime(DateTimeOffset time) =>
        Day(time) + " " + time.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    /// <summary>MacNumericDateFormat.display: an ISO day or timestamp in the
    /// chosen format; anything else unchanged.</summary>
    public static string Display(string value)
    {
        if (IsoDay().IsMatch(value)) return PropertyEditing.FormatDay(value, Format);
        if (!Timestamp().IsMatch(value)) return value;
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) && HasOffset().IsMatch(value))
        {
            return Day(time);
        }
        // Offset-free timestamps spell local wall time directly.
        return PropertyEditing.FormatDay(value[..10], Format);
    }

    /// <summary>A <c>CalendarDatePicker.DateFormat</c> template for the chosen format.</summary>
    public static string PickerFormat => Format
        .Replace("YYYY", "{year.full}", StringComparison.Ordinal)
        .Replace("MM", "{month.integer(2)}", StringComparison.Ordinal)
        .Replace("DD", "{day.integer(2)}", StringComparison.Ordinal);

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex IsoDay();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"(Z|[+-][0-9]{2}:?[0-9]{2})$")]
    private static partial Regex HasOffset();
}
