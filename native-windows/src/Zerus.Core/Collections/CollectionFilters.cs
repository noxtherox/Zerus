using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Collections;

/// <summary><c>NativeNoteSort</c>. <see cref="CollectionFilters.Fallback"/>
/// (Newest) applies until a favourite sort is chosen in Settings.</summary>
public enum NoteSort
{
    UpdatedDescending,
    UpdatedAscending,
    CreatedDescending,
    CreatedAscending,
    TitleAscending,
    TitleDescending,
}

/// <summary><c>NativeNoteDate</c>: the "Modified" filter.</summary>
public enum NoteDateRange
{
    Any,
    Today,
    Week,
    Month,
}

/// <summary><c>NativePropertyDateComparison</c>.</summary>
public enum PropertyDateComparison
{
    On,
    Before,
    After,
    OnOrBefore,
    OnOrAfter,
    Between,
}

/// <summary><c>NativePropertyCondition</c>.</summary>
public enum PropertyCondition
{
    Empty,
    NotEmpty,
    Checked,
    Unchecked,
    Number,
    RelativeDate,
}

/// <summary><c>NativeNumberComparison</c>.</summary>
public enum NumberComparison
{
    Equal,
    NotEqual,
    Greater,
    GreaterOrEqual,
    Less,
    LessOrEqual,
    Between,
}

/// <summary><c>NativeRelativeDate</c>. Ranges are resolved against the local
/// calendar day each time a view is evaluated; weeks start on Monday.</summary>
public enum RelativeDate
{
    Overdue,
    Today,
    Tomorrow,
    Yesterday,
    Next7,
    Last7,
    ThisWeek,
    ThisMonth,
    Next30,
    Last30,
    Upcoming,
}

public enum CollectionValueKind
{
    Text,
    Number,
    Checkbox,
}

/// <summary><c>NativeCollectionValue</c>: one typed front matter value. Text
/// and numbers with the same spelling are distinct.</summary>
public readonly record struct CollectionValue(CollectionValueKind Kind, string Value)
{
    public string Id => KindName(Kind) + ":" + Value;

    public string Label => Value.Length == 0 ? "Empty" : Value;

    internal static string KindName(CollectionValueKind kind) => kind switch
    {
        CollectionValueKind.Number => "number",
        CollectionValueKind.Checkbox => "checkbox",
        _ => "text",
    };

    /// <summary><c>NativeCollectionValue.values</c>.</summary>
    internal static List<CollectionValue> Values(AppleValue property) => property.Kind switch
    {
        AppleValueKind.List => property.Items.Select(item => new CollectionValue(CollectionValueKind.Text, item)).ToList(),
        AppleValueKind.Checkbox => [new CollectionValue(CollectionValueKind.Checkbox, property.Text == "true" ? "true" : "false")],
        AppleValueKind.Number => [new CollectionValue(CollectionValueKind.Number, CollectionText.SwiftDouble(property.Text) is { } number ? CollectionText.NumberString(number) : property.Text)],
        _ => [new CollectionValue(CollectionValueKind.Text, property.Text)],
    };

    /// <summary>The typed values of a note's property (none when absent or
    /// not representable).</summary>
    public static IReadOnlyList<CollectionValue> Of(string content, string name) =>
        new AppleFrontmatter(content).Entry(name)?.Value is { } value ? Values(value) : [];
}

/// <summary><c>NativeCollectionPropertyFilter</c>.</summary>
public sealed partial class PropertyFilter
{
    public PropertyFilter(string name) => Name = name;

    public string Name { get; set; }

    /// <summary>Null means "has the property"; an empty set deliberately
    /// matches no values.</summary>
    public HashSet<CollectionValue>? Values { get; set; }

    public PropertyDateComparison? DateComparison { get; set; }

    public string Date { get; set; } = string.Empty;

    public string EndDate { get; set; } = string.Empty;

    public PropertyCondition? Condition { get; set; }

    public NumberComparison NumberComparison { get; set; } = NumberComparison.Equal;

    public string Number { get; set; } = string.Empty;

    public string EndNumber { get; set; } = string.Empty;

    public RelativeDate RelativeDate { get; set; } = RelativeDate.Today;

    public PropertyFilter Clone()
    {
        var copy = (PropertyFilter)MemberwiseClone();
        copy.Values = Values is null ? null : [.. Values];
        return copy;
    }

    /// <summary>A blank, missing or unparseable value counts as empty.</summary>
    internal static bool IsEmpty(AppleValue? property) => property switch
    {
        null => true,
        { Kind: AppleValueKind.Text or AppleValueKind.Number } => AppleText.TrimWhitespaceAndNewlines(property.Text).Length == 0,
        { Kind: AppleValueKind.List } => property.Items.All(item => AppleText.TrimWhitespaceAndNewlines(item).Length == 0),
        _ => false,
    };

    /// <summary><c>parseNumber</c>: optional minus, digits with an optional
    /// fraction (or a leading-dot fraction), surrounding spaces ignored.</summary>
    public static double? ParseNumber(string value)
    {
        var trimmed = AppleText.TrimWhitespace(value);
        if (!NumberText().IsMatch(trimmed))
        {
            return null;
        }
        return double.Parse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    /// <summary>An incomplete number condition cannot be saved or applied.</summary>
    public bool IsComplete =>
        Condition != PropertyCondition.Number
        || (ParseNumber(Number) is not null && (NumberComparison != NumberComparison.Between || ParseNumber(EndNumber) is not null));

    public static bool IsDate(string value) => DatePattern().IsMatch(value);

    /// <summary>Whether a note's front matter satisfies this filter.</summary>
    public bool Matches(string content, DateTimeOffset now, TimeZoneInfo? zone = null) => Matches(new AppleFrontmatter(content), now, zone ?? TimeZoneInfo.Local);

    internal bool Matches(AppleFrontmatter fields, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (Condition is { } condition)
        {
            var property = fields.Entry(Name)?.Value;
            switch (condition)
            {
                case PropertyCondition.Empty:
                    return IsEmpty(property);
                case PropertyCondition.NotEmpty:
                    return !IsEmpty(property);
                case PropertyCondition.Checked:
                    return property is { Kind: AppleValueKind.Checkbox, Text: "true" };
                case PropertyCondition.Unchecked:
                    return property is { Kind: AppleValueKind.Checkbox, Text: "false" } || IsEmpty(property);
                case PropertyCondition.Number:
                    // An unfinished number leaves the list unchanged while typing.
                    if (!IsComplete || ParseNumber(Number) is not { } target)
                    {
                        return true;
                    }
                    if (property is not { Kind: AppleValueKind.Number } || ParseNumber(property.Text) is not { } value)
                    {
                        return false;
                    }
                    switch (NumberComparison)
                    {
                        case NumberComparison.Equal: return value == target;
                        case NumberComparison.NotEqual: return value != target;
                        case NumberComparison.Greater: return value > target;
                        case NumberComparison.GreaterOrEqual: return value >= target;
                        case NumberComparison.Less: return value < target;
                        case NumberComparison.LessOrEqual: return value <= target;
                        default:
                            var end = ParseNumber(EndNumber) ?? target;
                            return value >= Math.Min(target, end) && value <= Math.Max(target, end);
                    }
                default:
                    if (property is null)
                    {
                        return false;
                    }
                    var (start, last) = Bounds(RelativeDate, now, zone);
                    return CollectionValue.Values(property).Any(item => item.Kind == CollectionValueKind.Text && IsDate(item.Value)
                        && (start is null || RecordJson.SwiftCompare(item.Value, start) >= 0)
                        && (last is null || RecordJson.SwiftCompare(item.Value, last) <= 0));
            }
        }
        if (fields.Entry(Name)?.Value is not { } found)
        {
            return false;
        }
        if (DateComparison is { } comparison)
        {
            if (!IsDate(Date))
            {
                return false;
            }
            return CollectionValue.Values(found).Any(item =>
            {
                if (item.Kind != CollectionValueKind.Text || !IsDate(item.Value))
                {
                    return false;
                }
                var order = RecordJson.SwiftCompare(item.Value, Date);
                return comparison switch
                {
                    PropertyDateComparison.On => item.Value == Date,
                    PropertyDateComparison.Before => order < 0,
                    PropertyDateComparison.After => order > 0,
                    PropertyDateComparison.OnOrBefore => order <= 0,
                    PropertyDateComparison.OnOrAfter => order >= 0,
                    _ => IsDate(EndDate)
                        && RecordJson.SwiftCompare(item.Value, Min(Date, EndDate)) >= 0
                        && RecordJson.SwiftCompare(item.Value, Max(Date, EndDate)) <= 0,
                };
            });
        }
        return Values is null || CollectionValue.Values(found).Any(Values.Contains);
    }

    private static string Min(string a, string b) => RecordJson.SwiftCompare(a, b) <= 0 ? a : b;

    private static string Max(string a, string b) => RecordJson.SwiftCompare(a, b) >= 0 ? a : b;

    /// <summary><c>NativeRelativeDate.bounds</c>: inclusive yyyy-MM-dd
    /// bounds in <paramref name="zone"/>; null leaves that side open.</summary>
    public static (string? Start, string? End) Bounds(RelativeDate range, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        string Day(int offset, DateOnly? from = null) => (from ?? today).AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        switch (range)
        {
            case RelativeDate.Overdue: return (null, Day(-1));
            case RelativeDate.Today: return (Day(0), Day(0));
            case RelativeDate.Tomorrow: return (Day(1), Day(1));
            case RelativeDate.Yesterday: return (Day(-1), Day(-1));
            case RelativeDate.Next7: return (Day(0), Day(6));
            case RelativeDate.Last7: return (Day(-6), Day(0));
            case RelativeDate.Next30: return (Day(0), Day(29));
            case RelativeDate.Last30: return (Day(-29), Day(0));
            case RelativeDate.Upcoming: return (Day(1), null);
            case RelativeDate.ThisWeek:
                var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                return (Day(0, monday), Day(6, monday));
            default:
                var first = new DateOnly(today.Year, today.Month, 1);
                return (Day(0, first), Day(DateTime.DaysInMonth(today.Year, today.Month) - 1, first));
        }
    }

    [GeneratedRegex(@"^-?([0-9]+\.?[0-9]*|\.[0-9]+)\z")]
    private static partial Regex NumberText();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DatePattern();
}

/// <summary><c>NativeCollectionPropertyOption</c>: a property offered by
/// "Add filter", with every value seen in the collection.</summary>
public sealed record PropertyOption(string Name, IReadOnlySet<CollectionValue> Values, bool IsDate, bool IsNumber, bool IsCheckbox)
{
    public string Id => Name.ToLowerInvariant();
}

/// <summary>Creation and modification times of a file in the Files collection
/// (Unix milliseconds; null when unknown).</summary>
public readonly record struct FileDates(long? ModifiedMs, long? CreatedMs);

/// <summary>
/// Port of <c>NativeCollectionFilters</c> (native-ios/Sources/NativeCollectionFilters.swift):
/// sort, "Modified" range, archived notes, folder and file-extension
/// filters, and property filters matched all/any. <see cref="Apply"/>
/// reproduces the Swift filtering and ordering: pinned first, then the sort,
/// then the path.
/// <para>
/// The Apple apps start new and reset views with the favourite sort from
/// Settings (<c>NativeNoteSort.preferred</c>); here it is passed in.
/// </para>
/// </summary>
public sealed class CollectionFilters
{
    /// <summary><c>NativeNoteSort.fallback</c>: Newest.</summary>
    public const NoteSort Fallback = NoteSort.CreatedDescending;

    public CollectionFilters(NoteSort preferred = Fallback) => Sort = preferred;

    public NoteSort Sort { get; set; }

    public NoteDateRange Date { get; set; } = NoteDateRange.Any;

    public bool IncludeArchived { get; set; }

    public HashSet<string> Folders { get; set; } = new(StringComparer.Ordinal);

    public HashSet<string> Extensions { get; set; } = new(StringComparer.Ordinal);

    public bool MatchAnyProperty { get; set; }

    public List<PropertyFilter> Properties { get; set; } = [];

    /// <summary>The Settings labels (<c>NativeNoteSort.rawValue</c>).</summary>
    public static string Label(NoteSort sort) => sort switch
    {
        NoteSort.UpdatedDescending => "Recently updated",
        NoteSort.UpdatedAscending => "Least recently updated",
        NoteSort.CreatedDescending => "Newest",
        NoteSort.CreatedAscending => "Oldest",
        NoteSort.TitleAscending => "Title: A–Z",
        _ => "Title: Z–A",
    };

    /// <summary><c>NativeNoteSort.preferred</c>: the stored favourite, or
    /// Newest when it is missing or unreadable.</summary>
    public static NoteSort Preferred(string? stored) =>
        Enum.GetValues<NoteSort>().Where(sort => Label(sort) == stored).Cast<NoteSort?>().FirstOrDefault() ?? Fallback;

    /// <summary>The favourite sort is not counted as an active filter.</summary>
    public int ActiveCount(NoteSort preferred) =>
        (Sort == preferred ? 0 : 1) + (Date == NoteDateRange.Any ? 0 : 1) + (IncludeArchived ? 1 : 0) + Folders.Count + Extensions.Count + Properties.Count;

    public CollectionFilters Clone() => new(Sort)
    {
        Date = Date,
        IncludeArchived = IncludeArchived,
        Folders = new HashSet<string>(Folders, StringComparer.Ordinal),
        Extensions = new HashSet<string>(Extensions, StringComparer.Ordinal),
        MatchAnyProperty = MatchAnyProperty,
        Properties = Properties.Select(filter => filter.Clone()).ToList(),
    };

    private static int Days(NoteDateRange range) => range switch
    {
        NoteDateRange.Today => 1,
        NoteDateRange.Week => 7,
        NoteDateRange.Month => 30,
        _ => 0,
    };

    /// <summary>Start of the local day <c>days - 1</c> days ago, in Unix ms.</summary>
    private static long Threshold(NoteDateRange range, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var day = local.Date.AddDays(-(Days(range) - 1));
        // Calendar.startOfDay: the first existing moment of that day.
        while (zone.IsInvalidTime(day))
        {
            day = day.AddMinutes(1);
        }
        return new DateTimeOffset(day, zone.GetUtcOffset(day)).ToUnixTimeMilliseconds();
    }

    /// <summary>
    /// <c>NativeCollectionFilters.apply</c>. <paramref name="created"/> gives a
    /// note's file creation time in Unix ms (null falls back to its
    /// modification time, as in the Apple apps). <paramref name="fileNames"/>
    /// sorts File-hub notes by their document name.
    /// </summary>
    public List<ScannedNote> Apply(
        IReadOnlyList<ScannedNote> notes,
        string query = "",
        bool archiveOnly = false,
        bool fileNames = false,
        Func<ScannedNote, long?>? created = null,
        DateTimeOffset? now = null,
        TimeZoneInfo? zone = null)
    {
        var at = now ?? DateTimeOffset.Now;
        var timeZone = zone ?? TimeZoneInfo.Local;
        var threshold = Date == NoteDateRange.Any ? 0 : Threshold(Date, at, timeZone);
        var search = AppleText.TrimWhitespaceAndNewlines(query);
        var spaced = search.EnumerateRunes().Any(rune => Rune.IsWhiteSpace(rune));
        var sortingByTitle = Sort is NoteSort.TitleAscending or NoteSort.TitleDescending;
        var selected = new List<(ScannedNote Note, string Title, long Created)>();
        foreach (var note in notes)
        {
            if (CollectionText.Trashed(note.Path) || (archiveOnly ? !note.Archived : !(IncludeArchived || !note.Archived)))
            {
                continue;
            }
            if (Folders.Count > 0 && !Folders.Contains(CollectionText.Folder(note.Path)))
            {
                continue;
            }
            if (Extensions.Count > 0 && !(FileHub.Name(note.Content) is { } name && Extensions.Contains(CollectionText.Extension(name))))
            {
                continue;
            }
            if (Date != NoteDateRange.Any && note.UpdatedAtMs < threshold)
            {
                continue;
            }
            if (search.Length > 0 && !Matches(note, search, spaced))
            {
                continue;
            }
            if (Properties.Count > 0)
            {
                var fields = new AppleFrontmatter(note.Content);
                var matched = MatchAnyProperty
                    ? Properties.Any(filter => filter.Matches(fields, at, timeZone))
                    : Properties.All(filter => filter.Matches(fields, at, timeZone));
                if (!matched)
                {
                    continue;
                }
            }
            var title = sortingByTitle ? (fileNames ? FileHub.Name(note.Content) ?? note.Title : note.Title) : string.Empty;
            selected.Add((note, title, created?.Invoke(note) ?? note.UpdatedAtMs));
        }
        var sort = Sort;
        selected.Sort((left, right) =>
        {
            if (left.Note.Pinned != right.Note.Pinned)
            {
                return left.Note.Pinned ? -1 : 1;
            }
            var (a, b) = (left.Note, right.Note);
            switch (sort)
            {
                case NoteSort.UpdatedDescending when a.UpdatedAtMs != b.UpdatedAtMs:
                    return b.UpdatedAtMs.CompareTo(a.UpdatedAtMs);
                case NoteSort.UpdatedAscending when a.UpdatedAtMs != b.UpdatedAtMs:
                    return a.UpdatedAtMs.CompareTo(b.UpdatedAtMs);
                case NoteSort.CreatedDescending when left.Created != right.Created:
                    return right.Created.CompareTo(left.Created);
                case NoteSort.CreatedAscending when left.Created != right.Created:
                    return left.Created.CompareTo(right.Created);
                case NoteSort.TitleAscending or NoteSort.TitleDescending:
                    var result = CollectionText.StandardCompare(left.Title, right.Title);
                    if (result != 0)
                    {
                        return sort == NoteSort.TitleAscending ? result : -result;
                    }
                    break;
            }
            return RecordJson.SwiftCompare(a.Path, b.Path);
        });
        return selected.Select(item => item.Note).ToList();
    }

    /// <summary>A query without whitespace is searched in each part; a spaced
    /// query in the joined title, content and folder.</summary>
    private static bool Matches(ScannedNote note, string search, bool spaced)
    {
        var folder = CollectionText.Folder(note.Path);
        if (spaced)
        {
            return CollectionText.StandardContains(note.Title + " " + note.Content + " " + folder, search);
        }
        return CollectionText.StandardContains(note.Title, search) || CollectionText.StandardContains(note.Content, search) || CollectionText.StandardContains(folder, search);
    }

    /// <summary><c>NativeCollectionFilters.applyFiles</c> for the Files
    /// collection: property filters match no plain file.</summary>
    public List<string> ApplyFiles(IReadOnlyList<string> paths, IReadOnlyDictionary<string, FileDates> dates, string query = "", DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        if (Properties.Count > 0)
        {
            return [];
        }
        var threshold = Date == NoteDateRange.Any ? 0 : Threshold(Date, now ?? DateTimeOffset.Now, zone ?? TimeZoneInfo.Local);
        const long distantPast = long.MinValue;
        long Modified(string path) => dates.TryGetValue(path, out var value) ? value.ModifiedMs ?? distantPast : distantPast;
        long Created(string path) => dates.TryGetValue(path, out var value) ? value.CreatedMs ?? value.ModifiedMs ?? distantPast : distantPast;
        bool SameModified(string a, string b)
        {
            var (x, y) = (dates.TryGetValue(a, out var left), dates.TryGetValue(b, out var right));
            return x == y && (!x || left.ModifiedMs == right.ModifiedMs);
        }
        var result = paths.Where(path =>
            (query.Length == 0 || CollectionText.StandardContains(path, query))
            && (Folders.Count == 0 || Folders.Contains(AppleText.Folder(path)))
            && (Extensions.Count == 0 || Extensions.Contains(CollectionText.Extension(path)))
            && (Date == NoteDateRange.Any || Modified(path) >= threshold)).ToList();
        var sort = Sort;
        result.Sort((a, b) =>
        {
            switch (sort)
            {
                case NoteSort.UpdatedDescending when !SameModified(a, b):
                    return Modified(b).CompareTo(Modified(a));
                case NoteSort.UpdatedAscending when !SameModified(a, b):
                    return Modified(a).CompareTo(Modified(b));
                case NoteSort.CreatedDescending or NoteSort.CreatedAscending when Created(a) != Created(b):
                    return sort == NoteSort.CreatedDescending ? Created(b).CompareTo(Created(a)) : Created(a).CompareTo(Created(b));
                case NoteSort.TitleAscending or NoteSort.TitleDescending:
                    var order = CollectionText.StandardCompare(CollectionText.LastComponent(a), CollectionText.LastComponent(b));
                    if (order != 0)
                    {
                        return sort == NoteSort.TitleAscending ? order : -order;
                    }
                    break;
            }
            return RecordJson.SwiftCompare(a, b);
        });
        return result;
    }

    /// <summary>
    /// <c>NativeCollectionFilters.options</c>: every non-<c>zerus-</c> front
    /// matter key in <paramref name="notes"/> with its values. A property is a
    /// date, number or checkbox when its definitions all say so, or when it
    /// has no definition and every value has that form.
    /// <paramref name="definitions"/> gives a note's effective schema
    /// definitions (see <see cref="CollectionSchema"/>).
    /// </summary>
    public static List<PropertyOption> Options(IReadOnlyList<ScannedNote> notes, Func<string, IReadOnlyList<PropertyDefinition>>? definitions = null)
    {
        var options = new Dictionary<string, (string Name, HashSet<CollectionValue> Values)>(StringComparer.Ordinal);
        var types = new Dictionary<string, HashSet<PropertyType>>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            var defined = definitions?.Invoke(note.Path) ?? [];
            foreach (var entry in new AppleFrontmatter(note.Content).Entries)
            {
                if (entry.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase) || entry.Value is not { } value)
                {
                    continue;
                }
                var key = CollectionText.Lower(entry.Key);
                if (!options.TryGetValue(key, out var option))
                {
                    option = (entry.Key, []);
                    options[key] = option;
                }
                option.Values.UnionWith(CollectionValue.Values(value));
                if (defined.FirstOrDefault(definition => CollectionText.Lower(definition.Name) == key) is { } match)
                {
                    if (!types.TryGetValue(key, out var set))
                    {
                        types[key] = set = [];
                    }
                    set.Add(match.Type);
                }
            }
        }
        return options.Select(pair =>
        {
            var (name, values) = pair.Value;
            var declared = types.GetValueOrDefault(pair.Key) ?? [];
            bool Only(PropertyType type) => declared.Count == 1 && declared.Contains(type);
            var undeclared = declared.Count == 0 && values.Count > 0;
            return new PropertyOption(
                name,
                values,
                Only(PropertyType.Date) || (undeclared && values.All(value => value.Kind == CollectionValueKind.Text && PropertyFilter.IsDate(value.Value))),
                Only(PropertyType.Number) || (undeclared && values.All(value => value.Kind == CollectionValueKind.Number)),
                Only(PropertyType.Checkbox) || (undeclared && values.All(value => value.Kind == CollectionValueKind.Checkbox)));
        }).OrderBy(option => option.Name, CollectionText.Standard).ToList();
    }
}

/// <summary><c>NativeFileHub</c>: the document a <c>.zerus/files</c> note
/// stands for (only its name is needed here).</summary>
internal static partial class FileHub
{
    public static string? Name(string content)
    {
        var fields = new AppleFrontmatter(content);
        string? Text(string key) =>
            fields.Entry(key)?.Value is { Kind: AppleValueKind.Text } value && AppleText.TrimWhitespaceAndNewlines(value.Text) is { Length: > 0 } text ? text : null;
        if (Text("zerus-file-id") is null || Text("zerus-file-name") is not { } name || Text("zerus-file-kind") is not { } kind || kind is not ("vault" or "location" or "local"))
        {
            return null;
        }
        var path = Text("zerus-file-path") is { } raw ? Relative(raw) : null;
        var location = Text("zerus-file-location");
        if ((kind != "local" && path is null) || (kind == "location" && location is null))
        {
            return null;
        }
        return name;
    }

    private static string? Relative(string value)
    {
        value = value.Replace('\\', '/');
        if (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }
        if (value.Length == 0 || value.StartsWith('/') || DrivePath().IsMatch(value) || value.Any(char.IsControl)
            || value.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }
        return value;
    }

    [GeneratedRegex("^[A-Za-z]:/")]
    private static partial Regex DrivePath();
}

/// <summary>Foundation string behaviour the collection code relies on.</summary>
internal static class CollectionText
{
    private static CompareInfo Info => CultureInfo.CurrentCulture.CompareInfo;

    /// <summary><c>localizedStandardCompare</c>: case-insensitive, numeric,
    /// with a deterministic order for strings that differ only by case.</summary>
    public static int StandardCompare(string? left, string? right)
    {
        left ??= string.Empty;
        right ??= string.Empty;
        var result = Info.Compare(left, right, CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.NumericOrdering);
        if (result != 0 || left == right)
        {
            return Math.Sign(result);
        }
        result = Info.Compare(left, right, CompareOptions.NumericOrdering);
        return result != 0 ? Math.Sign(result) : Math.Sign(string.CompareOrdinal(left, right));
    }

    public static readonly IComparer<string> Standard = Comparer<string>.Create(StandardCompare);

    /// <summary><c>localizedStandardContains</c>: case- and diacritic-insensitive.</summary>
    public static bool StandardContains(string source, string value) =>
        Info.IndexOf(source, value, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth) >= 0;

    /// <summary>Swift <c>lowercased()</c> (full Unicode lowercase mapping).</summary>
    public static string Lower(string value) => value.ToLowerInvariant();

    public static bool Trashed(string path) => path.StartsWith(".trash/", StringComparison.Ordinal);

    /// <summary><c>NoteDocument.folder</c>: the logical parent folder; saved
    /// links and file notes report their collection names.</summary>
    public static string Folder(string path)
    {
        var logical = Trashed(path) ? path[7..] : path;
        if (logical.StartsWith(".zerus/links/", StringComparison.Ordinal)) return "Saved links";
        if (logical.StartsWith(".zerus/files/", StringComparison.Ordinal)) return "Files";
        return AppleText.Folder(logical);
    }

    public static string Extension(string path) => Lower(AppleText.PathExtension(path));

    public static string LastComponent(string path) => path.LastIndexOf('/') is var slash and >= 0 ? path[(slash + 1)..] : path;

    /// <summary>Swift <c>Double(String)</c> (strtod over the whole text):
    /// an optional sign, then a decimal number, a hexadecimal one
    /// (<c>0x1.8p1</c>), <c>inf</c>, <c>infinity</c> or <c>nan</c> in any
    /// case. Surrounding whitespace, digit grouping and "∞" are refused.</summary>
    public static double? SwiftDouble(string text)
    {
        if (text.Length == 0 || char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])) return null;
        var negative = text[0] == '-';
        var body = text[0] is '+' or '-' ? text[1..] : text;
        if (body.Equals("inf", StringComparison.OrdinalIgnoreCase) || body.Equals("infinity", StringComparison.OrdinalIgnoreCase))
        {
            return negative ? double.NegativeInfinity : double.PositiveInfinity;
        }
        if (body.Equals("nan", StringComparison.OrdinalIgnoreCase)) return double.NaN;
        if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return HexDouble(body[2..]) is { } hex ? (negative ? -hex : hex) : null;
        if (body.Length == 0 || !(char.IsAsciiDigit(body[0]) || body[0] == '.')) return null;
        return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    /// <summary>A C99 hexadecimal float body (after "0x"): hex digits with an
    /// optional fraction and an optional binary exponent <c>p±n</c>.</summary>
    private static double? HexDouble(string body)
    {
        var index = 0;
        double mantissa = 0;
        var digits = 0;
        var scale = 0;
        for (; index < body.Length && char.IsAsciiHexDigit(body[index]); index++, digits++) mantissa = mantissa * 16 + Convert.ToInt32(body[index].ToString(), 16);
        if (index < body.Length && body[index] == '.')
        {
            for (index++; index < body.Length && char.IsAsciiHexDigit(body[index]); index++, digits++, scale -= 4) mantissa = mantissa * 16 + Convert.ToInt32(body[index].ToString(), 16);
        }
        if (digits == 0) return null;
        if (index < body.Length && body[index] is 'p' or 'P')
        {
            var exponent = body[(index + 1)..];
            if (!int.TryParse(exponent, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power) || exponent.Length == 0 || !char.IsAsciiDigit(exponent[^1])) return null;
            scale += power;
            index = body.Length;
        }
        return index == body.Length ? mantissa * Math.Pow(2, scale) : null;
    }

    /// <summary><c>NSNumber(value: Double).stringValue</c> (<c>%0.16g</c>).</summary>
    public static string NumberString(double value) =>
        value.ToString("G16", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
}
