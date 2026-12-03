using System.Globalization;
using System.Text.RegularExpressions;

namespace Zerus.Core;

public enum PropertyType
{
    Text,
    Url,
    Number,
    Date,
    Checkbox,
    List,
    Relation,
    Unsupported,
}

/// <summary>A property definition from <c>.zerus/properties.json</c>
/// (NativePropertyDefinition), effective for a note's folder chain.</summary>
public sealed record PropertyDefinition(string Name, PropertyType Type, string Owner, IReadOnlyList<string> Options, bool Multiple, bool Hidden)
{
    public string Label => Type == PropertyType.Url ? "URL" : Type.ToString();
}

/// <summary>A property row for the inspector: a schema definition, a value
/// in the note's front matter, or both.</summary>
public sealed record PropertyField(string Name, PropertyDefinition? Definition, PropertyType Type, string? Display, IReadOnlyList<string> Items, bool Checked, bool HasValue, bool Complex);

/// <summary>A new value for <see cref="PropertyEditing.Set"/> (NativePropertyValue).</summary>
public sealed record PropertyInput(PropertyType Type, string Text = "", IReadOnlyList<string>? Items = null, bool Checked = false);

/// <summary>
/// Typed front matter editing as in the macOS inspector (MacPropertyViews,
/// MacWorkspace.setProperty): values are validated against the folder's
/// property definitions and written with NativeFrontmatter.setting, which
/// replaces a line in place or inserts before the closing <c>---</c>.
/// </summary>
public static partial class PropertyEditing
{
    public const string SchemaPath = ".zerus/properties.json";

    /// <summary>Effective definitions for a note (NativePropertyDefinition.effective):
    /// owners from the vault root down to the note's folder; deeper ones win.</summary>
    public static List<PropertyDefinition> Definitions(string root, string notePath)
    {
        var file = Path.Combine(root, SchemaPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(file))
        {
            return [];
        }
        if (AppleJson.Parse(File.ReadAllBytes(file)) is not Dictionary<string, object?> schemas)
        {
            throw new NoteOperationException("The property definitions are not a valid JSON object.");
        }
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var parts = logical.Split('/')[..^1].Take(8).ToArray();
        var owners = parts.Length == 0 ? [string.Empty] : Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count))).ToList();
        var result = new List<PropertyDefinition>();
        foreach (var owner in owners)
        {
            if (!schemas.TryGetValue(owner, out var raw))
            {
                continue;
            }
            if (raw is not List<object?> list || list.Any(item => item is not Dictionary<string, object?>))
            {
                throw new NoteOperationException($"The property definitions for {(owner.Length == 0 ? "Vault root" : owner)} are invalid.");
            }
            foreach (var item in list.Cast<Dictionary<string, object?>>())
            {
                var definition = Decoded(item, owner);
                var index = result.FindIndex(existing => existing.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) result[index] = definition;
                else result.Add(definition);
            }
        }
        return result;
    }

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
        var options = raw.GetValueOrDefault("listOptions") is List<object?> items && items.All(item => item is string)
            ? items.Cast<string>().ToList()
            : [];
        return new PropertyDefinition(name, kind, owner, options,
            raw.GetValueOrDefault("listMultiple") is true,
            raw.GetValueOrDefault("relationHidden") is true);
    }

    /// <summary>The inspector's rows: visible definitions in schema order,
    /// then other front matter keys in file order (zerus-* hidden).</summary>
    public static List<PropertyField> Fields(IReadOnlyList<PropertyDefinition> definitions, string content)
    {
        var frontmatter = new AppleFrontmatter(content);
        var fields = new List<PropertyField>();
        foreach (var definition in definitions.Where(definition => !definition.Hidden))
        {
            fields.Add(Field(definition.Name, definition, frontmatter.Entry(definition.Name)));
        }
        foreach (var entry in frontmatter.Entries)
        {
            if (entry.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase)
                || definitions.Any(definition => definition.Name.Equals(entry.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            fields.Add(Field(entry.Key, null, entry));
        }
        return fields;
    }

    private static PropertyField Field(string name, PropertyDefinition? definition, AppleEntry? entry)
    {
        var value = entry?.Value;
        var type = definition?.Type ?? Inferred(value);
        return new PropertyField(
            entry?.Key ?? name,
            definition,
            type,
            value?.Display,
            value is null ? [] : value.Kind == AppleValueKind.List ? value.Items : value.Display.Length == 0 ? [] : [value.Display],
            value is { Kind: AppleValueKind.Checkbox, Text: "true" },
            entry is not null,
            entry is not null && value is null);
    }

    /// <summary>NativePropertyType.inferred for undefined keys.</summary>
    private static PropertyType Inferred(AppleValue? value) => value?.Kind switch
    {
        AppleValueKind.Number => PropertyType.Number,
        AppleValueKind.Checkbox => PropertyType.Checkbox,
        AppleValueKind.List => PropertyType.List,
        AppleValueKind.Text when IsoDay().IsMatch(value.Text) => PropertyType.Date,
        _ => PropertyType.Text,
    };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex IsoDay();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_ .-]{0,59}$")]
    private static partial Regex PropertyName();

    /// <summary>Sets (or clears, when <paramref name="input"/> is null) a
    /// property, validating it like MacWorkspace.setProperty and
    /// NativePropertyDefinition.validateValue. Returns the new content.</summary>
    public static string Set(string content, string name, PropertyInput? input, PropertyDefinition? definition)
    {
        if (name.Length == 0 || name.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("Zerus-managed properties cannot be edited here.");
        }
        if (!PropertyName().IsMatch(name))
        {
            throw new NoteOperationException("Use a property name of up to 60 letters, numbers, spaces, dots, hyphens or underscores.");
        }
        if (definition?.Type == PropertyType.Relation)
        {
            throw new NoteOperationException("Relations need their dedicated paired editor. This value was left unchanged.");
        }
        AppleValue? value = input is null ? null : Value(input);
        if (definition is not null && value is not null)
        {
            ValidateValue(definition, value);
        }
        return new AppleFrontmatter(content).Setting(name, value);
    }

    private static AppleValue Value(PropertyInput input) => input.Type switch
    {
        PropertyType.Checkbox => new AppleValue(AppleValueKind.Checkbox, input.Checked ? "true" : "false", []),
        // MacPropertyEditor: Double(text) != nil, saved exactly as typed (" 5" is refused).
        PropertyType.Number => Collections.CollectionText.SwiftDouble(input.Text) is not null
            ? new AppleValue(AppleValueKind.Number, input.Text, [])
            : throw new NoteOperationException("Enter a number."),
        PropertyType.Date => DateOnly.TryParseExact(input.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? AppleValue.FromText(input.Text)
            : throw new NoteOperationException("Choose a valid calendar date."),
        PropertyType.List => AppleValue.FromList(input.Items ?? input.Text.Split(',').Select(item => item.Trim()).Where(item => item.Length > 0).ToList()),
        _ => AppleValue.FromText(input.Text),
    };

    internal static void ValidateValue(PropertyDefinition definition, AppleValue value)
    {
        if (definition.Hidden || definition.Type == PropertyType.Unsupported)
        {
            throw new NoteOperationException("This property is hidden or unsupported.");
        }
        switch (definition.Type, value.Kind)
        {
            case (PropertyType.Checkbox, AppleValueKind.Checkbox):
            case (PropertyType.Text, AppleValueKind.Text):
                return;
            case (PropertyType.Number, AppleValueKind.Number):
                if (Collections.CollectionText.SwiftDouble(value.Text) is not { } number || !double.IsFinite(number))
                    throw new NoteOperationException("Enter a finite number.");
                return;
            case (PropertyType.Date, AppleValueKind.Text):
                if (!IsoDay().IsMatch(value.Text) || !DateOnly.TryParseExact(value.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new NoteOperationException("Choose a valid date.");
                return;
            case (PropertyType.Url, AppleValueKind.Text):
                if (value.Text.Length > 0 && !(Uri.TryCreate(value.Text, UriKind.Absolute, out var uri) && uri.Scheme.Length > 0))
                    throw new NoteOperationException("Enter a complete URL including its scheme.");
                return;
            case (PropertyType.List, AppleValueKind.Text or AppleValueKind.List):
                var selections = value.Kind == AppleValueKind.List ? value.Items : value.Text.Length == 0 ? [] : [value.Text];
                if (!definition.Multiple && selections.Count > 1)
                    throw new NoteOperationException("This list accepts one value.");
                if (!selections.All(item => definition.Options.Any(option => string.Equals(option, item, StringComparison.OrdinalIgnoreCase))))
                    throw new NoteOperationException("A selected list choice is not available on this note.");
                return;
            default:
                throw new NoteOperationException("The value does not match this property’s type.");
        }
    }

    /// <summary>MacNumericDateFormat.display: an ISO day or timestamp as a
    /// local day in the chosen format (such as "DD/MM/YYYY"); anything else,
    /// including impossible days like 2026-02-30, is shown unchanged.</summary>
    public static string FormatDay(string value, string format) => NumericDateFormat.Display(value, format);

    /// <summary>MacNumericDateFormat.parse: typed text in the chosen format as
    /// an ISO day; null when it isn't a real date (or is empty).</summary>
    public static string? ParseDay(string text, string format) =>
        NumericDateFormat.Parse(text, format) is { Length: > 0 } day ? day : null;
}
