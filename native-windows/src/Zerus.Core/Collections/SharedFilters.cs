using System.Globalization;
using System.Text.RegularExpressions;

namespace Zerus.Core.Collections;

/// <summary>
/// Port of <c>MacSharedFilters</c> (native-macos/Sources/MacSharedFilters.swift):
/// the portable <c>filters</c> object of a <c>.zerus/views.json</c> or
/// <c>saved-views.json</c> view, shared with the desktop and web clients.
/// <see cref="Patch"/> changes only the fields these controls own and keeps
/// every other key (such as <c>typeKeys</c> and <c>fileExtensions</c>).
/// Folder and extension filters are not part of the shared format.
/// </summary>
public static partial class SharedFilters
{
    private static readonly (NoteSort Sort, string Key)[] Sorts =
    [
        (NoteSort.UpdatedDescending, "updated-desc"), (NoteSort.UpdatedAscending, "updated-asc"),
        (NoteSort.CreatedDescending, "created-desc"), (NoteSort.CreatedAscending, "created-asc"),
        (NoteSort.TitleAscending, "title-asc"), (NoteSort.TitleDescending, "title-desc"),
    ];

    private static readonly (PropertyDateComparison Value, string Key)[] Dates =
    [
        (PropertyDateComparison.On, "on"), (PropertyDateComparison.Before, "before"), (PropertyDateComparison.After, "after"),
        (PropertyDateComparison.OnOrBefore, "on-or-before"), (PropertyDateComparison.OnOrAfter, "on-or-after"), (PropertyDateComparison.Between, "between"),
    ];

    private static readonly (PropertyCondition Value, string Key)[] Conditions =
    [
        (PropertyCondition.Empty, "empty"), (PropertyCondition.NotEmpty, "not-empty"), (PropertyCondition.Checked, "checked"),
        (PropertyCondition.Unchecked, "unchecked"), (PropertyCondition.Number, "number"), (PropertyCondition.RelativeDate, "relative-date"),
    ];

    private static readonly (NumberComparison Value, string Key)[] Numbers =
    [
        (NumberComparison.Equal, "eq"), (NumberComparison.NotEqual, "neq"), (NumberComparison.Greater, "gt"), (NumberComparison.GreaterOrEqual, "gte"),
        (NumberComparison.Less, "lt"), (NumberComparison.LessOrEqual, "lte"), (NumberComparison.Between, "between"),
    ];

    private static readonly (RelativeDate Value, string Key)[] RelativeDates =
    [
        (RelativeDate.Overdue, "before-today"), (RelativeDate.Today, "today"), (RelativeDate.Tomorrow, "tomorrow"), (RelativeDate.Yesterday, "yesterday"),
        (RelativeDate.Next7, "next-7-days"), (RelativeDate.Last7, "last-7-days"), (RelativeDate.ThisWeek, "this-week"), (RelativeDate.ThisMonth, "this-month"),
        (RelativeDate.Next30, "next-30-days"), (RelativeDate.Last30, "last-30-days"), (RelativeDate.Upcoming, "after-today"),
    ];

    private static T? Find<T>((T Value, string Key)[] table, object? key) where T : struct =>
        key is string text ? table.Where(pair => pair.Key == text).Select(pair => (T?)pair.Value).FirstOrDefault() : null;

    private static string Key<T>((T Value, string Key)[] table, T value) where T : struct =>
        table.First(pair => EqualityComparer<T>.Default.Equals(pair.Value, value)).Key;

    /// <summary>Filters that cannot be stored (an unfinished number, a missing
    /// date, or no accepted values) keep the view a local draft.</summary>
    public static bool CanPersist(CollectionFilters filters) =>
        filters.Properties.All(filter =>
        {
            if (filter.Condition is not null) return filter.IsComplete;
            if (filter.DateComparison is { } comparison)
                return PropertyFilter.IsDate(filter.Date) && (comparison != PropertyDateComparison.Between || PropertyFilter.IsDate(filter.EndDate));
            return filter.Values is not { Count: 0 };
        });

    /// <summary>Reads a stored <c>filters</c> object; anything missing or
    /// unreadable takes its default, and the sort defaults to
    /// <paramref name="preferred"/>.</summary>
    public static CollectionFilters Decode(object? value, NoteSort preferred)
    {
        var raw = value as Dictionary<string, object?> ?? [];
        var filters = new CollectionFilters(Find(Sorts, raw.GetValueOrDefault("sort")) ?? preferred);
        filters.Date = raw.GetValueOrDefault("date") switch
        {
            "today" => NoteDateRange.Today,
            "last-7-days" => NoteDateRange.Week,
            "last-30-days" => NoteDateRange.Month,
            _ => NoteDateRange.Any,
        };
        filters.IncludeArchived = AsBool(raw.GetValueOrDefault("showArchived")) ?? false;
        filters.MatchAnyProperty = raw.GetValueOrDefault("propertyMatch") is "any";
        foreach (var property in AppleJson.Objects(raw.GetValueOrDefault("properties")) ?? [])
        {
            if (property.GetValueOrDefault("name") is not string rawName || AppleText.TrimWhitespaceAndNewlines(rawName) is not { Length: > 0 } name)
            {
                continue;
            }
            if (DecodeCondition(property.GetValueOrDefault("condition"), name) is { } condition)
            {
                filters.Properties.Add(condition);
                continue;
            }
            var date = property.GetValueOrDefault("date") as Dictionary<string, object?>;
            var comparison = Find(Dates, date?.GetValueOrDefault("operator"));
            var start = date?.GetValueOrDefault("date") as string ?? string.Empty;
            var end = date?.GetValueOrDefault("endDate") as string ?? string.Empty;
            var validDate = comparison is not null && PropertyFilter.IsDate(start) && (comparison != PropertyDateComparison.Between || PropertyFilter.IsDate(end));
            var keys = Strings(property.GetValueOrDefault("valueKeys"))
                ?? (property.GetValueOrDefault("valueKey") is string single ? [single] : null);
            // Desktop normalization discards an empty accepted-value set.
            if (keys is { Count: 0 } && !validDate)
            {
                continue;
            }
            filters.Properties.Add(new PropertyFilter(name)
            {
                Values = keys is null ? null : keys.Select(DecodeValue).OfType<CollectionValue>().ToHashSet(),
                DateComparison = validDate ? comparison : null,
                Date = validDate ? start : string.Empty,
                EndDate = validDate ? end : string.Empty,
            });
        }
        return filters;
    }

    /// <summary>Swift <c>as? Bool</c>: a JSON boolean, or the number 0 or 1.</summary>
    internal static bool? AsBool(object? value) => value switch
    {
        bool flag => flag,
        AppleJsonNumber { Raw: "0" } => false,
        AppleJsonNumber { Raw: "1" } => true,
        _ => null,
    };

    /// <summary>Swift <c>as? [String]</c>.</summary>
    internal static List<string>? Strings(object? value) =>
        value is List<object?> list && list.All(item => item is string) ? list.Cast<string>().ToList() : null;

    /// <summary>Conditions are stored beside <c>valueKeys: null</c>, so a
    /// client that predates them reads the filter as "has property".</summary>
    private static PropertyFilter? DecodeCondition(object? value, string name)
    {
        if (value is not Dictionary<string, object?> raw || Find(Conditions, raw.GetValueOrDefault("kind")) is not { } condition)
        {
            return null;
        }
        var filter = new PropertyFilter(name) { Condition = condition };
        switch (condition)
        {
            case PropertyCondition.Number:
                if (Find(Numbers, raw.GetValueOrDefault("operator")) is not { } comparison || NumberText(raw.GetValueOrDefault("value")) is not { } number)
                {
                    return null;
                }
                filter.NumberComparison = comparison;
                filter.Number = number;
                if (comparison == NumberComparison.Between)
                {
                    if (NumberText(raw.GetValueOrDefault("endValue")) is not { } end)
                    {
                        return null;
                    }
                    filter.EndNumber = end;
                }
                break;
            case PropertyCondition.RelativeDate:
                if (Find(RelativeDates, raw.GetValueOrDefault("range")) is not { } range)
                {
                    return null;
                }
                filter.RelativeDate = range;
                break;
        }
        return filter;
    }

    /// <summary><c>NSNumber.stringValue</c> of a parsed JSON number.</summary>
    private static string? NumberText(object? value)
    {
        if (value is not AppleJsonNumber { Raw: var raw })
        {
            return null;
        }
        if (IntegerText().IsMatch(raw) && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return integer.ToString(CultureInfo.InvariantCulture);
        }
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? CollectionText.NumberString(number)
            : null;
    }

    private static Dictionary<string, object?> EncodeCondition(PropertyFilter filter, PropertyCondition condition)
    {
        var raw = new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = Key(Conditions, condition) };
        switch (condition)
        {
            case PropertyCondition.Number:
                raw["operator"] = Key(Numbers, filter.NumberComparison);
                raw["value"] = JsonDouble(PropertyFilter.ParseNumber(filter.Number) ?? 0);
                if (filter.NumberComparison == NumberComparison.Between)
                {
                    raw["endValue"] = JsonDouble(PropertyFilter.ParseNumber(filter.EndNumber) ?? 0);
                }
                break;
            case PropertyCondition.RelativeDate:
                raw["range"] = Key(RelativeDates, filter.RelativeDate);
                break;
        }
        return raw;
    }

    /// <summary>A Swift <c>Double</c> for <c>JSONSerialization</c>. Whole
    /// numbers are written without a fraction; others are kept as their
    /// shortest spelling, which the Apple-exact writer refuses.</summary>
    private static AppleJsonNumber JsonDouble(double value) =>
        new(value == Math.Floor(value) && Math.Abs(value) < 1e15 && !(value == 0 && double.IsNegative(value))
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture));

    internal static CollectionValue? DecodeValue(string key)
    {
        var separator = key.IndexOf(':', StringComparison.Ordinal);
        if (separator < 0)
        {
            return null;
        }
        CollectionValueKind? kind = key[..separator] switch
        {
            "string" => CollectionValueKind.Text,
            "number" => CollectionValueKind.Number,
            "boolean" => CollectionValueKind.Checkbox,
            _ => null,
        };
        return kind is { } found ? new CollectionValue(found, key[(separator + 1)..]) : null;
    }

    internal static string ValueKey(CollectionValue value) => value.Kind switch
    {
        CollectionValueKind.Number => "number:",
        CollectionValueKind.Checkbox => "boolean:",
        _ => "string:",
    } + value.Value;

    /// <summary>Writes <paramref name="filters"/> into a stored <c>filters</c>
    /// object, keeping keys owned by other clients (including unknown keys of
    /// a property filter with the same name).</summary>
    public static Dictionary<string, object?> Patch(CollectionFilters filters, object? value)
    {
        var raw = value is Dictionary<string, object?> existing ? (Dictionary<string, object?>)AppleJson.Clone(existing)! : new Dictionary<string, object?>(StringComparer.Ordinal);
        raw["sort"] = Key(Sorts, filters.Sort);
        raw["date"] = filters.Date switch
        {
            NoteDateRange.Today => "today",
            NoteDateRange.Week => "last-7-days",
            NoteDateRange.Month => "last-30-days",
            _ => null,
        };
        raw["showArchived"] = filters.IncludeArchived;
        raw["propertyMatch"] = filters.MatchAnyProperty ? "any" : "all";
        var old = AppleJson.Objects(raw.GetValueOrDefault("properties")) ?? [];
        raw["properties"] = filters.Properties.Select(filter =>
        {
            var match = old.FirstOrDefault(item => item.GetValueOrDefault("name") is string name && AppleText.EqualsIgnoringCase(name, filter.Name));
            var property = match is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : (Dictionary<string, object?>)AppleJson.Clone(match)!;
            property["name"] = filter.Name;
            if (filter.Condition is { } condition)
            {
                property["condition"] = EncodeCondition(filter, condition);
                property["valueKeys"] = null;
                property.Remove("valueKey");
                property.Remove("date");
                return (object?)property;
            }
            property.Remove("condition");
            property["valueKeys"] = filter.Values?.OrderBy(item => item.Id, RecordJson.Swift).Select(item => (object?)ValueKey(item)).ToList();
            property.Remove("valueKey");
            if (filter.DateComparison is { } comparison)
            {
                var date = property.GetValueOrDefault("date") is Dictionary<string, object?> stored
                    ? (Dictionary<string, object?>)AppleJson.Clone(stored)!
                    : new Dictionary<string, object?>(StringComparer.Ordinal);
                date["operator"] = Key(Dates, comparison);
                date["date"] = filter.Date;
                if (comparison == PropertyDateComparison.Between) date["endDate"] = filter.EndDate;
                else date.Remove("endDate");
                property["date"] = date;
            }
            else
            {
                property.Remove("date");
            }
            return property;
        }).ToList();
        return raw;
    }

    [GeneratedRegex("^-?(0|[1-9][0-9]*)$")]
    private static partial Regex IntegerText();
}
