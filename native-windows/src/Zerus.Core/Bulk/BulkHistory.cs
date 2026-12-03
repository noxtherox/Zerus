using System.Globalization;
using System.Text.RegularExpressions;

namespace Zerus.Core.Bulk;

/// <summary><c>NativeBulkOperation</c>.</summary>
public enum BulkOperation
{
    Set,
    Clear,
    Add,
    Remove,
}

public enum BulkValueKind
{
    Text,
    Number,
    Checkbox,
    List,
}

/// <summary><c>NativePropertyValue</c> as the bulk planner and its receipts
/// use it. A checkbox keeps <c>"true"</c>/<c>"false"</c> in <see cref="Text"/>.</summary>
public sealed record BulkValue(BulkValueKind Kind, string Text, IReadOnlyList<string> Items)
{
    public static BulkValue FromText(string text) => new(BulkValueKind.Text, text, []);

    public static BulkValue FromNumber(string text) => new(BulkValueKind.Number, text, []);

    public static BulkValue FromCheckbox(bool value) => new(BulkValueKind.Checkbox, value ? "true" : "false", []);

    public static BulkValue FromList(IEnumerable<string> items) => new(BulkValueKind.List, string.Empty, items.ToList());

    public string Display => Kind == BulkValueKind.List ? string.Join(", ", Items) : Text;

    /// <summary><c>selections</c>: list items, else the display text when not empty.</summary>
    public IReadOnlyList<string> Selections => Kind == BulkValueKind.List ? Items : Display.Length == 0 ? [] : [Display];

    public bool SameAs(BulkValue? other) =>
        other is not null && other.Kind == Kind && other.Text == Text && other.Items.SequenceEqual(Items, StringComparer.Ordinal);

    internal static bool Same(BulkValue? left, BulkValue? right) => left is null ? right is null : left.SameAs(right);

    internal AppleValue Apple => new((AppleValueKind)(int)Kind, Text, Items.ToList());

    internal static BulkValue? From(AppleValue? value) => value is null ? null : new((BulkValueKind)(int)value.Kind, value.Text, value.Items.ToList());
}

/// <summary><c>NativeBulkPropertyChange</c>.</summary>
public sealed record BulkPropertyChange(string Name, BulkOperation Operation = BulkOperation.Set, BulkValue? Value = null)
{
    public string Id => Name.ToLowerInvariant();
}

/// <summary><c>NativeBulkMutation</c>.</summary>
public sealed record BulkMutation(bool? Pinned = null, bool? Archived = null, IReadOnlyList<BulkPropertyChange>? Properties = null)
{
    public IReadOnlyList<BulkPropertyChange> Changes => Properties ?? [];

    public string Label => Pinned is { } pin ? (pin ? "Pin notes" : "Unpin notes")
        : Archived is { } archive ? (archive ? "Archive notes" : "Unarchive notes")
        : "Update properties";
}

/// <summary><c>NativeBulkField</c>. <see cref="Applied"/> is false once undone.</summary>
public sealed class BulkField
{
    public required string Name { get; init; }
    public BulkValue? Before { get; init; }
    public BulkValue? After { get; init; }
    public BulkOperation Operation { get; init; }
    public IReadOnlyList<string> Delta { get; init; } = [];
    public bool Relation { get; init; }
    public bool Applied { get; set; } = true;
    public string? DefinitionKey { get; init; }

    internal BulkField Copy() => new()
    {
        Name = Name, Before = Before, After = After, Operation = Operation, Delta = Delta, Relation = Relation, Applied = Applied, DefinitionKey = DefinitionKey,
    };
}

/// <summary><c>NativeBulkEntry</c>: one note of a bulk action.</summary>
public sealed class BulkEntry
{
    public required string StableId { get; init; }
    public required string Title { get; init; }
    public required List<BulkField> Fields { get; init; }

    internal BulkEntry Copy() => new() { StableId = StableId, Title = Title, Fields = Fields.Select(field => field.Copy()).ToList() };
}

/// <summary><c>NativeBulkRecord</c>: one entry of Organization history.</summary>
public sealed class BulkRecord
{
    public required Guid Id { get; init; }

    /// <summary>Seconds since 2001-01-01 (Foundation's reference date), as
    /// written: a parsed record keeps its original spelling.</summary>
    public required string DateRaw { get; init; }

    public required string Label { get; init; }
    public required List<BulkEntry> Entries { get; init; }
    public int? BoundaryVersion { get; init; }

    /// <summary>The record as read, kept verbatim while it is unchanged.</summary>
    internal Dictionary<string, object?>? Raw { get; init; }

    internal string? RawEncoding { get; init; }

    public DateTimeOffset Date => BulkHistory.ReferenceDate.AddSeconds(double.Parse(DateRaw, NumberStyles.Float, CultureInfo.InvariantCulture));

    public int AppliedCount => Entries.SelectMany(entry => entry.Fields).Count(item => item.Applied);

    public int FieldCount => Entries.SelectMany(entry => entry.Fields).Count();

    public string Status => AppliedCount == 0 ? "Undone" : AppliedCount == FieldCount ? "Applied" : "Partially undone";

    internal BulkRecord Copy() => new()
    {
        Id = Id, DateRaw = DateRaw, Label = Label, Entries = Entries.Select(entry => entry.Copy()).ToList(), BoundaryVersion = BoundaryVersion, Raw = Raw, RawEncoding = RawEncoding,
    };
}

/// <summary>
/// <c>.zerus/native-bulk-history.json</c> (<c>NativeBulkHistory</c> in
/// native-ios/Sources/NativeBulkActions.swift): version 1, the newest 10
/// records of the last 90 days. Records are the Swift <c>JSONEncoder</c>
/// encoding (sorted keys, Foundation reference-date seconds, UUIDs in
/// upper case, enum payloads as <c>{"text":{"_0":…}}</c>) re-serialized by
/// <c>JSONSerialization</c> pretty-printed with sorted keys and unescaped
/// slashes. Unchanged records, unknown keys and foreign top-level keys are
/// kept as read.
/// </summary>
public static partial class BulkHistory
{
    public const string Path = ".zerus/native-bulk-history.json";

    internal static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary><c>NativeBulkHistory.read</c>: null bytes are an empty history.</summary>
    public static List<BulkRecord> Read(byte[]? data)
    {
        if (data is null)
        {
            return [];
        }
        const string Unsupported = "Bulk action history uses an unsupported format. Its file and your notes were left unchanged.";
        object? parsed;
        try
        {
            parsed = AppleJson.Parse(data);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new NoteOperationException(Unsupported);
        }
        if (parsed is not Dictionary<string, object?> top || top.GetValueOrDefault("version") is not AppleJsonNumber { Raw: "1" }
            || AppleJson.Objects(top.GetValueOrDefault("records")) is not { } raws)
        {
            throw new NoteOperationException(Unsupported);
        }
        var records = new List<BulkRecord>();
        foreach (var raw in raws)
        {
            BulkRecord record;
            try
            {
                record = DecodeRecord(raw);
            }
            catch (Exception error) when (error is FormatException or InvalidCastException or KeyNotFoundException or OverflowException)
            {
                throw new NoteOperationException(Unsupported);
            }
            records.Add(record);
        }
        if (records.Select(record => record.Id).Distinct().Count() != records.Count)
        {
            throw new NoteOperationException("Bulk action history contains duplicate actions and is preserved without changes.");
        }
        foreach (var record in records)
        {
            if (record.BoundaryVersion is not (null or 1) || !double.IsFinite(double.Parse(record.DateRaw, NumberStyles.Float, CultureInfo.InvariantCulture))
                || record.Entries.Count == 0 || record.Entries.Select(entry => entry.StableId).Distinct(StringComparer.Ordinal).Count() != record.Entries.Count)
            {
                throw new NoteOperationException("A bulk action has unsupported note records and was preserved.");
            }
            foreach (var entry in record.Entries)
            {
                if (entry.Fields.Any(field => field.DefinitionKey is { } key && !KeyPattern().IsMatch(key)))
                {
                    throw new NoteOperationException("A bulk action has an unsupported property definition key and was preserved.");
                }
                if (!StableIdPattern().IsMatch(entry.StableId) || entry.Fields.Count == 0
                    || entry.Fields.Select(field => field.Name.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Count() != entry.Fields.Count
                    || !entry.Fields.All(field => NamePattern().IsMatch(field.Name)
                        && (!field.Name.ToLowerInvariant().StartsWith("zerus-", StringComparison.Ordinal)
                            || (field.Name is "zerus-pinned" or "zerus-archived" && !field.Relation && field.Operation == BulkOperation.Set && field.Delta.Count == 0))))
                {
                    throw new NoteOperationException("A bulk action contains unsupported fields and was preserved without applying it.");
                }
            }
        }
        return records;
    }

    /// <summary><c>NativeBulkHistory.encode</c>.</summary>
    public static byte[] Encode(IReadOnlyList<BulkRecord> records, byte[]? original)
    {
        var top = original is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : AppleJson.Parse(original) as Dictionary<string, object?> ?? new(StringComparer.Ordinal);
        Read(original);
        var next = new List<object?>();
        foreach (var record in records)
        {
            var encoded = EncodeRecord(record);
            if (record.Raw is { } raw && record.RawEncoding == AppleJson.Write(encoded, pretty: false, emptyContainers: false, fractions: true))
            {
                next.Add(raw);
                continue;
            }
            var merged = record.Raw is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : (Dictionary<string, object?>)AppleJson.Clone(record.Raw)!;
            foreach (var pair in encoded)
            {
                merged[pair.Key] = pair.Value;
            }
            next.Add(merged);
        }
        top["version"] = new AppleJsonNumber("1");
        top["records"] = next;
        return NoteEdit.Utf8.GetBytes(AppleJson.Write(top, pretty: true, emptyContainers: true, fractions: true));
    }

    /// <summary>A new record dated <paramref name="now"/>.</summary>
    internal static BulkRecord NewRecord(DateTimeOffset now, string label, List<BulkEntry> entries) => new()
    {
        Id = Guid.NewGuid(),
        DateRaw = DateNumber(now),
        Label = label,
        Entries = entries,
        BoundaryVersion = 1,
    };

    /// <summary><c>JSONSerialization</c> writes a <c>Double</c> as <c>%.17g</c>.</summary>
    internal static string DateNumber(DateTimeOffset date) =>
        ((date - ReferenceDate).Ticks / (double)TimeSpan.TicksPerSecond).ToString("G17", CultureInfo.InvariantCulture);

    // ---- Codable ----

    private static BulkRecord DecodeRecord(Dictionary<string, object?> raw)
    {
        var id = Guid.ParseExact((string)raw["id"]!, "D");
        var date = raw["date"] is AppleJsonNumber number ? number.Raw : throw new FormatException();
        var entries = ((List<object?>)raw["entries"]!).Select(item => DecodeEntry((Dictionary<string, object?>)item!)).ToList();
        int? boundary = raw.TryGetValue("boundaryVersion", out var version) && version is not null
            ? int.Parse(((AppleJsonNumber)version).Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : null;
        var record = new BulkRecord { Id = id, DateRaw = date, Label = (string)raw["label"]!, Entries = entries, BoundaryVersion = boundary, Raw = raw };
        return new BulkRecord
        {
            Id = record.Id, DateRaw = record.DateRaw, Label = record.Label, Entries = record.Entries, BoundaryVersion = record.BoundaryVersion, Raw = raw,
            RawEncoding = AppleJson.Write(EncodeRecord(record), pretty: false, emptyContainers: false, fractions: true),
        };
    }

    private static BulkEntry DecodeEntry(Dictionary<string, object?> raw) => new()
    {
        StableId = (string)raw["stableID"]!,
        Title = (string)raw["title"]!,
        Fields = ((List<object?>)raw["fields"]!).Select(item => DecodeField((Dictionary<string, object?>)item!)).ToList(),
    };

    private static BulkField DecodeField(Dictionary<string, object?> raw) => new()
    {
        Name = (string)raw["name"]!,
        Before = raw.TryGetValue("before", out var before) ? DecodeValue(before) : null,
        After = raw.TryGetValue("after", out var after) ? DecodeValue(after) : null,
        Operation = (string)raw["operation"]! switch
        {
            "Set" => BulkOperation.Set,
            "Clear" => BulkOperation.Clear,
            "Add" => BulkOperation.Add,
            "Remove" => BulkOperation.Remove,
            _ => throw new FormatException(),
        },
        Delta = ((List<object?>)raw["delta"]!).Select(item => (string)item!).ToList(),
        Relation = (bool)raw["relation"]!,
        Applied = (bool)raw["applied"]!,
        DefinitionKey = raw.TryGetValue("definitionKey", out var key) && key is not null ? (string)key : null,
    };

    private static BulkValue? DecodeValue(object? raw)
    {
        if (raw is null)
        {
            return null;
        }
        var map = (Dictionary<string, object?>)raw;
        if (map.Count != 1)
        {
            throw new FormatException();
        }
        var (kind, payload) = map.First();
        var inner = ((Dictionary<string, object?>)payload!)["_0"];
        return kind switch
        {
            "text" => BulkValue.FromText((string)inner!),
            "number" => BulkValue.FromNumber((string)inner!),
            "checkbox" => BulkValue.FromCheckbox((bool)inner!),
            "list" => BulkValue.FromList(((List<object?>)inner!).Select(item => (string)item!)),
            _ => throw new FormatException(),
        };
    }

    internal static Dictionary<string, object?> EncodeRecord(BulkRecord record)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = record.Id.ToString("D").ToUpperInvariant(),
            ["date"] = new AppleJsonNumber(record.DateRaw),
            ["label"] = record.Label,
            ["entries"] = record.Entries.Select(entry => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["stableID"] = entry.StableId,
                ["title"] = entry.Title,
                ["fields"] = entry.Fields.Select(field => (object?)EncodeField(field)).ToList(),
            }).ToList(),
        };
        if (record.BoundaryVersion is { } boundary)
        {
            result["boundaryVersion"] = new AppleJsonNumber(boundary.ToString(CultureInfo.InvariantCulture));
        }
        return result;
    }

    private static Dictionary<string, object?> EncodeField(BulkField field)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = field.Name,
            ["operation"] = field.Operation.ToString(),
            ["delta"] = field.Delta.Select(item => (object?)item).ToList(),
            ["relation"] = field.Relation,
            ["applied"] = field.Applied,
        };
        if (field.Before is not null) result["before"] = EncodeValue(field.Before);
        if (field.After is not null) result["after"] = EncodeValue(field.After);
        if (field.DefinitionKey is not null) result["definitionKey"] = field.DefinitionKey;
        return result;
    }

    private static Dictionary<string, object?> EncodeValue(BulkValue value)
    {
        object? payload = value.Kind switch
        {
            BulkValueKind.Checkbox => value.Text == "true",
            BulkValueKind.List => value.Items.Select(item => (object?)item).ToList(),
            _ => value.Text,
        };
        var key = value.Kind switch
        {
            BulkValueKind.Text => "text",
            BulkValueKind.Number => "number",
            BulkValueKind.Checkbox => "checkbox",
            _ => "list",
        };
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [key] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["_0"] = payload } };
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    private static partial Regex StableIdPattern();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_ .-]{0,59}$")]
    private static partial Regex NamePattern();
}
