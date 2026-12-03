using System.Globalization;
using System.Text.RegularExpressions;

namespace Zerus.Core.Collections;

/// <summary>
/// One read of <c>.zerus/properties.json</c> for a collection
/// (<c>NativeSchemaSnapshot</c>): effective definitions per note folder,
/// cached for this snapshot only.
/// </summary>
public sealed class CollectionSchema
{
    private readonly Dictionary<string, object?>? _owners;
    private readonly string? _error;
    private readonly Dictionary<string, IReadOnlyList<PropertyDefinition>> _cache = new(StringComparer.Ordinal);

    private CollectionSchema(byte[]? bytes)
    {
        Bytes = bytes;
        if (bytes is null)
        {
            return;
        }
        try
        {
            _owners = AppleJson.Parse(bytes) as Dictionary<string, object?>;
            _error = _owners is null ? "The property definitions are not a valid JSON object." : null;
        }
        catch (System.Text.Json.JsonException)
        {
            _error = "The property definitions are not valid JSON.";
        }
    }

    /// <summary>The file's bytes; null when the vault has no definitions.</summary>
    public byte[]? Bytes { get; }

    public static CollectionSchema Load(string root) => new(CollectionViews.ReadOptional(root, PropertyEditing.SchemaPath));

    public static CollectionSchema FromBytes(byte[]? bytes) => new(bytes);

    /// <summary>Owners from the vault root to the note's folder (at most 8 levels).</summary>
    private static List<string> Owners(string notePath)
    {
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var parts = logical.Split('/', StringSplitOptions.RemoveEmptyEntries)[..^1].Take(8).ToArray();
        return parts.Length == 0 ? [string.Empty] : Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count))).ToList();
    }

    /// <summary>Effective definitions for a note; an unreadable schema gives
    /// none (Swift <c>try? schema.effective(notePath:)</c>).</summary>
    public IReadOnlyList<PropertyDefinition> Effective(string notePath)
    {
        var folder = AppleText.Folder(notePath);
        if (_cache.TryGetValue(folder, out var cached))
        {
            return cached;
        }
        IReadOnlyList<PropertyDefinition> result;
        try
        {
            result = Resolve(notePath, check: false);
        }
        catch (NoteOperationException)
        {
            result = [];
        }
        _cache[folder] = result;
        return result;
    }

    /// <summary><c>checkedEffective</c>: refuses an unreadable schema or
    /// repeated names in an owner of the note's folder chain.</summary>
    internal List<PropertyDefinition> CheckedEffective(string notePath) => Resolve(notePath, check: true);

    private List<PropertyDefinition> Resolve(string notePath, bool check)
    {
        if (_error is not null)
        {
            throw new NoteOperationException(_error);
        }
        var result = new List<PropertyDefinition>();
        if (_owners is null)
        {
            return result;
        }
        foreach (var owner in Owners(notePath))
        {
            if (!_owners.TryGetValue(owner, out var raw))
            {
                continue;
            }
            if (AppleJson.Objects(raw) is not { } items)
            {
                throw new NoteOperationException($"The property definitions for {(owner.Length == 0 ? "Vault root" : owner)} are invalid.");
            }
            var definitions = items.Select(item => Decoded(item, owner)).ToList();
            if (check && definitions.Select(definition => CollectionText.Lower(definition.Name)).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
            {
                throw new NoteOperationException($"{(owner.Length == 0 ? "Vault root" : owner)} has duplicate definitions. Resolve them before changing relations.");
            }
            foreach (var definition in definitions)
            {
                var index = result.FindIndex(existing => existing.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) result[index] = definition;
                else result.Add(definition);
            }
        }
        return result;
    }

    /// <summary>As <c>PropertyEditing.Definitions</c> decodes a definition.</summary>
    private static PropertyDefinition Decoded(Dictionary<string, object?> raw, string owner)
    {
        if (raw.GetValueOrDefault("name") is not string name || raw.GetValueOrDefault("type") is not string type)
        {
            throw new NoteOperationException("A property definition is missing its name or type.");
        }
        var kind = type switch
        {
            "text" => PropertyType.Text,
            "url" => PropertyType.Url,
            "number" => PropertyType.Number,
            "date" => PropertyType.Date,
            "checkbox" => PropertyType.Checkbox,
            "list" => PropertyType.List,
            "relation" => PropertyType.Relation,
            _ => PropertyType.Unsupported,
        };
        var options = SharedFilters.Strings(raw.GetValueOrDefault("listOptions")) ?? [];
        return new PropertyDefinition(name, kind, owner, options, raw.GetValueOrDefault("listMultiple") is true, raw.GetValueOrDefault("relationHidden") is true);
    }
}

/// <summary>A gallery or board group (<c>MacCollectionGroup</c>). A null
/// <see cref="Value"/> is the "No value" group, distinct from a literal value.</summary>
public sealed record CollectionGroup(string? Value, List<ScannedNote> Notes, bool? Checkbox = null, string? RelationPath = null)
{
    public string Id => RelationPath is not null ? "relation:" + RelationPath
        : Checkbox is { } flag ? "checkbox:" + (flag ? "true" : "false")
        : Value is not null ? "value:" + Value
        : "absent";
}

/// <summary>Calendar buckets: notes by <c>yyyy-MM-dd</c> day (undated notes
/// under ""), and the navigation order of the month's dated notes, then the
/// undated ones.</summary>
public sealed record CalendarBuckets(IReadOnlyDictionary<string, List<ScannedNote>> Dated, IReadOnlyList<string> Order);

public enum TableCellKind
{
    Empty,
    Text,
    Chips,
    Checkbox,
}

/// <summary>A table cell: "No value", text, up to six chips (lists and
/// relations, with <see cref="More"/> hidden), or a checkbox.</summary>
public sealed record TableCell(TableCellKind Kind, string Text, IReadOnlyList<string> Chips, int More, bool Checked);

/// <summary>A gallery card's cover: the first image of the body.
/// <see cref="Candidates"/> are absolute paths to try in order (none for a
/// remote URL). <see cref="Uncertain"/> marks a cover the Mac might pick
/// differently (HTML images, reference-style images or ambiguous Markdown).</summary>
public sealed record GalleryCover(string Reference, string Caption, IReadOnlyList<string> Candidates, bool Uncertain);

/// <summary>
/// Port of <c>MacCollectionValues</c> (native-macos/Sources/MacCollectionConfiguration.swift)
/// and the value helpers of <c>MacCollectionViews</c>: collection fields,
/// gallery groups, board columns, calendar days, table cells and covers.
/// Absent values are distinct from a literal "No value", and dates are
/// local calendar days.
/// </summary>
public static partial class CollectionValues
{
    private static AppleValue? Value(ScannedNote note, string name) => new AppleFrontmatter(note.Content).Entry(name)?.Value;

    /// <summary><c>NativePropertyType.inferred</c>.</summary>
    private static PropertyType Inferred(AppleValue value) => value.Kind switch
    {
        AppleValueKind.Number => PropertyType.Number,
        AppleValueKind.Checkbox => PropertyType.Checkbox,
        AppleValueKind.List => PropertyType.List,
        _ => PropertyFilter.IsDate(value.Text) ? PropertyType.Date : PropertyType.Text,
    };

    /// <summary><c>NativePropertyValue.selections</c>.</summary>
    private static List<string> Selections(AppleValue? value) =>
        value is null ? [] : value.Kind == AppleValueKind.List ? [.. value.Items] : value.Display.Length == 0 ? [] : [value.Display];

    /// <summary>
    /// <c>MacWorkspace.collectionFields</c>: the visible, supported definitions
    /// of the folder collection <paramref name="folder"/> (null for smart
    /// collections), then those of the shown notes, then undefined front
    /// matter keys with an inferred type, by name.
    /// </summary>
    public static List<PropertyDefinition> Fields(IReadOnlyList<ScannedNote> notes, CollectionSchema schema, string? folder = null)
    {
        var owned = folder is null ? [] : schema.Effective(folder + "/.collection.md").Where(field => !field.Hidden && field.Type != PropertyType.Unsupported).ToList();
        var fields = new Dictionary<string, PropertyDefinition>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            var defined = schema.Bytes is null ? [] : schema.Effective(note.Path);
            foreach (var field in defined.Where(field => !field.Hidden && field.Type != PropertyType.Unsupported))
            {
                fields[CollectionText.Lower(field.Name)] = field;
            }
            foreach (var entry in new AppleFrontmatter(note.Content).Entries)
            {
                if (entry.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase) || entry.Value is not { } value)
                {
                    continue;
                }
                var key = CollectionText.Lower(entry.Key);
                if (!fields.ContainsKey(key) && !defined.Any(field => CollectionText.Lower(field.Name) == key && (field.Hidden || field.Type == PropertyType.Unsupported)))
                {
                    fields[key] = new PropertyDefinition(entry.Key, Inferred(value), string.Empty, [], false, false);
                }
            }
        }
        var found = fields.Values.Where(field => !owned.Any(own => CollectionText.Lower(own.Name) == CollectionText.Lower(field.Name)));
        return owned.Concat(found).OrderBy(field => field.Name, CollectionText.Standard).ToList();
    }

    private static PropertyDefinition? Named(IReadOnlyList<PropertyDefinition> fields, string? name, Func<PropertyDefinition, bool> allowed) =>
        name is null ? null : fields.FirstOrDefault(field => allowed(field) && AppleText.EqualsIgnoringCase(field.Name, name));

    /// <summary>The gallery/table grouping property: lists that allow several
    /// values cannot group, and relations group only in the gallery.</summary>
    public static PropertyDefinition? GroupingField(IReadOnlyList<PropertyDefinition> fields, CollectionLayout layout, ViewMode mode) =>
        Named(fields, layout.GroupBy ?? string.Empty, field => (mode == ViewMode.Gallery || field.Type != PropertyType.Relation)
            && field.Type != PropertyType.Unsupported && !(field.Type == PropertyType.List && field.Multiple));

    /// <summary>The calendar's date property.</summary>
    public static PropertyDefinition? CalendarField(IReadOnlyList<PropertyDefinition> fields, CollectionLayout layout) =>
        Named(fields, layout.DateProperty ?? string.Empty, field => field.Type == PropertyType.Date);

    /// <summary>The table/card properties, in the stored order.</summary>
    public static List<PropertyDefinition> VisibleFields(IReadOnlyList<PropertyDefinition> fields, CollectionLayout layout) =>
        layout.VisibleProperties.Select(name => Named(fields, name, _ => true)).OfType<PropertyDefinition>().ToList();

    /// <summary>The distinct non-empty values a card shows on the board.</summary>
    public static List<string> BoardValues(ScannedNote note, string name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Selections(Value(note, name)).Where(value => value.Length > 0 && seen.Add(value)).ToList();
    }

    /// <summary>
    /// <c>galleryGroups</c>: observed values in collection order. A list
    /// places a card in each distinct value's group. With
    /// <paramref name="relationNotes"/>, values that resolve to exactly one
    /// note are grouped by that note.
    /// </summary>
    public static List<CollectionGroup> GalleryGroups(IReadOnlyList<ScannedNote> notes, string name, IReadOnlyList<ScannedNote>? relationNotes = null)
    {
        var result = new List<CollectionGroup>();
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var resolutions = new Dictionary<string, string>(StringComparer.Ordinal);
        var candidates = relationNotes?.Select(note => new AppleNote(note.Path, note.Content)).ToList();
        string? Target(string raw)
        {
            if (candidates is null)
            {
                return null;
            }
            if (!resolutions.TryGetValue(raw, out var path))
            {
                var literal = raw.StartsWith("[[", StringComparison.Ordinal) && raw.EndsWith("]]", StringComparison.Ordinal) ? raw : "[[" + raw + "]]";
                var matches = AppleReference.FromWikilink(literal)?.Targets(candidates) ?? [];
                path = matches.Count == 1 ? matches[0].Path : string.Empty;
                resolutions[raw] = path;
            }
            return path.Length == 0 ? null : path;
        }
        foreach (var note in notes)
        {
            var property = Value(note, name);
            bool? checkbox = property is { Kind: AppleValueKind.Checkbox } ? property.Text == "true" : null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var values = Selections(property).Where(value => value.Length > 0 && seen.Add(value)).ToList();
            var groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in values.Count == 0 ? [null] : values.Select(value => (string?)value))
            {
                var relationPath = checkbox is null && value is not null ? Target(value) : null;
                var group = new CollectionGroup(value, [], checkbox, relationPath);
                if (!groups.Add(group.Id))
                {
                    continue;
                }
                if (indexes.TryGetValue(group.Id, out var index))
                {
                    result[index].Notes.Add(note);
                }
                else
                {
                    indexes[group.Id] = result.Count;
                    result.Add(group with { Notes = [note] });
                }
            }
        }
        return result;
    }

    /// <summary>
    /// <c>boardGroups</c>: the "No value" column, then the definition's
    /// options, then other observed values, reordered by the stored column
    /// order. A note with several values appears in each value's column; a
    /// comma in scalar text is part of its one label. <paramref name="overrides"/>
    /// shows pending moves.
    /// </summary>
    public static List<CollectionGroup> BoardGroups(IReadOnlyList<ScannedNote> notes, PropertyDefinition field, IReadOnlyList<string> order, IReadOnlyDictionary<string, List<string>>? overrides = null)
    {
        var labels = field.Options.ToList();
        var members = new Dictionary<string, List<ScannedNote>>(StringComparer.Ordinal);
        var absent = new List<ScannedNote>();
        foreach (var note in notes)
        {
            var values = overrides?.GetValueOrDefault(note.Path) ?? BoardValues(note, field.Name);
            if (values.Count == 0)
            {
                absent.Add(note);
            }
            foreach (var value in values)
            {
                if (!labels.Contains(value))
                {
                    labels.Add(value);
                }
                if (!members.TryGetValue(value, out var list))
                {
                    members[value] = list = [];
                }
                list.Add(note);
            }
        }
        var keys = new List<string> { CollectionLayout.NoValue };
        keys.AddRange(labels);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return order.Where(keys.Contains).Concat(keys).Where(seen.Add)
            .Select(key => key == CollectionLayout.NoValue
                ? new CollectionGroup(null, absent)
                : new CollectionGroup(key, members.GetValueOrDefault(key) ?? []))
            .ToList();
    }

    /// <summary>The local calendar day of a note's date property: the first
    /// ten characters of a text value, when they are a real yyyy-MM-dd date.</summary>
    public static DateOnly? Day(ScannedNote note, string name)
    {
        if (Value(note, name) is not { Kind: AppleValueKind.Text } value)
        {
            return null;
        }
        var elements = StringInfo.ParseCombiningCharacters(value.Text);
        if (elements.Length < 10)
        {
            return null;
        }
        var day = elements.Length == 10 ? value.Text : value.Text[..elements[10]];
        return PropertyFilter.IsDate(day) && AsciiDay().IsMatch(day)
            && DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    /// <summary><c>calendar(notes:name:month:)</c>.</summary>
    public static CalendarBuckets Calendar(IReadOnlyList<ScannedNote> notes, string name, int year, int month)
    {
        var dated = new Dictionary<string, List<ScannedNote>>(StringComparer.Ordinal);
        var ordered = new List<(ScannedNote Note, DateOnly? Date, int Offset)>();
        foreach (var note in notes)
        {
            var date = Day(note, name);
            var key = date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
            if (!dated.TryGetValue(key, out var list))
            {
                dated[key] = list = [];
            }
            list.Add(note);
            if (date is { } day && (day.Year != year || day.Month != month))
            {
                continue;
            }
            ordered.Add((note, date, ordered.Count));
        }
        var order = ordered.OrderBy(item => item.Date ?? DateOnly.MaxValue).ThenBy(item => item.Offset).Select(item => item.Note.Path).ToList();
        return new CalendarBuckets(dated, order);
    }

    /// <summary>
    /// A table cell as <c>MacCollectionViews.tableValue</c> shows it. Dates use
    /// <paramref name="dateFormat"/> (e.g. "DD/MM/YYYY"; null keeps
    /// yyyy-MM-dd); relations show the related notes' titles, resolved in
    /// <paramref name="notes"/>.
    /// </summary>
    public static TableCell Cell(ScannedNote note, PropertyDefinition field, string? dateFormat = null, IReadOnlyList<ScannedNote>? notes = null)
    {
        if (Value(note, field.Name) is not { } value || value.Display.Length == 0)
        {
            return new TableCell(TableCellKind.Empty, "No value", [], 0, false);
        }
        switch (field.Type)
        {
            case PropertyType.Relation or PropertyType.List:
                var candidates = field.Type == PropertyType.Relation ? (notes ?? []).Select(item => new AppleNote(item.Path, item.Content)).ToList() : null;
                var labels = Selections(value).Select(item => candidates is null ? item : RelationTitle(item, candidates)).ToList();
                return new TableCell(TableCellKind.Chips, string.Join(", ", labels), labels.Take(6).ToList(), Math.Max(0, labels.Count - 6), false);
            case PropertyType.Checkbox:
                return new TableCell(TableCellKind.Checkbox, value.Display == "true" ? "Checked" : "Unchecked", [], 0, value.Display == "true");
            case PropertyType.Date:
                return new TableCell(TableCellKind.Text, dateFormat is null ? value.Display : PropertyEditing.FormatDay(value.Display, dateFormat), [], 0, false);
            default:
                return new TableCell(TableCellKind.Text, value.Display, [], 0, false);
        }
    }

    private static string RelationTitle(string text, IReadOnlyList<AppleNote> notes)
    {
        if (AppleReference.FromWikilink("[[" + text + "]]") is not { } reference)
        {
            return "Unavailable note";
        }
        return reference.Targets(notes).FirstOrDefault()?.Title ?? (reference.ExplicitLabel ? reference.Label : "Unavailable note");
    }

    /// <summary>
    /// The card cover (<c>MacCollectionCoverLoader.load</c>): the first image
    /// in the body outside code, Markdown or a lone HTML <c>img</c>, with the
    /// files it may refer to (<see cref="VaultFiles.ResourceCandidates"/>).
    /// </summary>
    public static GalleryCover? Cover(ScannedNote note, string root)
    {
        var body = new AppleNote(note.Path, note.Content).Body;
        var links = MoveMarkdown.Links(body).Where(link => link.Image).OrderBy(link => link.Start).ToList();
        if (links.Count == 0)
        {
            return null;
        }
        var first = links[0];
        var caption = string.Empty;
        var uncertain = first.Uncertain || first.Kind != MoveLinkKind.Destination;
        if (first.Kind == MoveLinkKind.Destination)
        {
            // The label is between the "![" before the destination's "(" and its "]".
            var close = body.LastIndexOf("](", first.Start, StringComparison.Ordinal);
            var open = close < 0 ? -1 : body.LastIndexOf("![", close, StringComparison.Ordinal);
            if (open >= 0)
            {
                caption = Unescape(body[(open + 2)..close]);
                if (WidthSuffix().Match(caption) is { Success: true } width && int.TryParse(width.Value[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size is >= 1 and <= 8192)
                {
                    caption = caption[..width.Index];
                }
            }
            else
            {
                uncertain = true;
            }
            // An earlier "![" may be a reference-style image the Mac would pick
            // (or only an example in code); either way this choice is not certain.
            uncertain |= open > 0 && body.LastIndexOf("![", open - 1, StringComparison.Ordinal) >= 0;
        }
        return new GalleryCover(first.Value, caption, VaultFiles.ResourceCandidates(first.Value, note.Path, root), uncertain);
    }

    private static string Unescape(string label)
    {
        var builder = new System.Text.StringBuilder();
        for (var index = 0; index < label.Length; index++)
        {
            // CommonMark backslash escapes: ASCII punctuation only.
            if (label[index] == '\\' && index + 1 < label.Length && label[index + 1] is > ' ' and < '\u007F' && !char.IsAsciiLetterOrDigit(label[index + 1]))
            {
                index++;
            }
            builder.Append(label[index]);
        }
        return builder.ToString();
    }

    [GeneratedRegex(@"\|[0-9]+$")]
    private static partial Regex WidthSuffix();

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex AsciiDay();
}
