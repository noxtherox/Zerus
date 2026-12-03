using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core.Properties;

/// <summary>
/// A folder property definition from <c>.zerus/properties.json</c> with every
/// setting the Apple apps read (<c>NativePropertyDefinition</c> in
/// native-ios/Sources/NoteProperties.swift and PropertySchema.swift).
/// <see cref="Options"/>/<see cref="Multiple"/> belong to lists; the
/// <c>Relation…</c> settings to relations.
/// </summary>
public sealed partial record FolderProperty(
    string Name,
    PropertyType Type,
    string Owner = "",
    IReadOnlyList<string>? Options = null,
    bool Multiple = false,
    bool Hidden = false,
    string? RelationTypeKey = null,
    bool RelationMultiple = false,
    string? RelationPairId = null,
    bool RelationInverseHidden = false)
{
    public IReadOnlyList<string> Choices => Options ?? [];

    /// <summary><c>id</c>: names are unique without regard to case.</summary>
    public string Id => Name.ToLowerInvariant();

    /// <summary><c>NativePropertyType.label</c>.</summary>
    public string Label => TypeLabel(Type);

    public static string TypeLabel(PropertyType type) => type == PropertyType.Url ? "URL" : type.ToString();

    internal static string RawType(PropertyType type) => type.ToString().ToLowerInvariant();

    internal static PropertyType ParseType(string type) => type switch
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

    /// <summary><c>NativePropertyDefinition.decoded(_:owner:)</c>.</summary>
    internal static FolderProperty Decode(Dictionary<string, object?> raw, string owner)
    {
        // Validates names, types and relation settings with the Apple messages.
        var apple = AppleDefinition.Decoded(raw, owner);
        var options = raw.GetValueOrDefault("listOptions") is List<object?> items && items.All(item => item is string)
            ? items.Cast<string>().ToList()
            : [];
        return new FolderProperty(apple.Name, ParseType(apple.Type), owner, options,
            raw.GetValueOrDefault("listMultiple") is true, apple.Hidden, apple.RelationTypeKey, apple.RelationMultiple,
            apple.RelationPairId, apple.RelationInverseHidden);
    }

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_ .-]{0,59}$")]
    private static partial Regex NamePattern();

    /// <summary><c>validated()</c>: an ordinary (non-relation) definition with
    /// trimmed, case-insensitively unique choices. Relation settings are dropped.</summary>
    public FolderProperty Validated()
    {
        if (!NamePattern().IsMatch(Name) || Name != AppleText.TrimWhitespaceAndNewlines(Name) || Name.ToLowerInvariant().StartsWith("zerus-", StringComparison.Ordinal))
        {
            throw new NoteOperationException("Use up to 60 letters, numbers, spaces, dots, hyphens or underscores. Zerus-managed names are reserved.");
        }
        if (Type is PropertyType.Relation or PropertyType.Unsupported)
        {
            throw new NoteOperationException("Choose a supported property type.");
        }
        var normalized = new List<string>();
        foreach (var choice in Choices)
        {
            var value = AppleText.TrimWhitespaceAndNewlines(choice);
            if (value.Length > 0 && !normalized.Any(existing => existing.Equals(value, StringComparison.OrdinalIgnoreCase)))
            {
                normalized.Add(value);
            }
        }
        if (Type == PropertyType.List && normalized.Count == 0)
        {
            throw new NoteOperationException("Add at least one list choice.");
        }
        return new FolderProperty(Name, Type, Owner, normalized, Multiple, Hidden);
    }

    /// <summary><c>validatedRelation()</c>.</summary>
    public FolderProperty ValidatedRelation()
    {
        if (Type != PropertyType.Relation)
        {
            throw new NoteOperationException("Choose a relation definition.");
        }
        _ = new FolderProperty(Name, PropertyType.Text).Validated();
        AppleSchema.ValidateOwner(Owner);
        AppleSchema.ValidateOwner(RelationTypeKey ?? string.Empty);
        return this;
    }

    /// <summary><c>MacSchemaForm.definition(owner:)</c>: the editor's fields as
    /// a validated definition. <paramref name="multiple"/> means multiple
    /// choices for a list and multiple notes for a relation.</summary>
    public static FolderProperty FromForm(string owner, string name, PropertyType type, IReadOnlyList<string> choices, bool multiple, string target, bool hidden, bool inverseHidden)
    {
        var value = new FolderProperty(name, type, owner, choices.ToList(), multiple, hidden, target, multiple, null, inverseHidden);
        return type == PropertyType.Relation ? value.ValidatedRelation() : value.Validated();
    }

    /// <summary>The review's one-line description (MacSchemaReview <c>detail</c>).</summary>
    public string Detail
    {
        get
        {
            var parts = new List<string> { Label };
            if (Type == PropertyType.List)
            {
                parts.Add(string.Join(", ", Choices.Select(option => "“" + option + "”")));
                parts.Add(Multiple ? "multiple choices" : "single choice");
            }
            if (Type == PropertyType.Relation)
            {
                parts.Add(RelationTypeKey is { Length: > 0 } key ? key : "any folder");
                parts.Add(RelationMultiple ? "multiple notes" : "one note");
                parts.Add(Hidden ? "hidden" : "visible");
                parts.Add(RelationInverseHidden ? "inverse hidden" : "inverse visible");
            }
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Reading <c>.zerus/properties.json</c> as the Apple apps'
/// <c>JSONSerialization</c> object, and writing it back exactly.</summary>
internal static class SchemaJson
{
    public const string Path = ".zerus/properties.json";

    public static Dictionary<string, object?>? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }
        object? parsed;
        try
        {
            parsed = AppleJson.Parse(NoteEdit.Utf8.GetBytes(text));
        }
        catch (JsonException)
        {
            throw new NoteOperationException("The property definitions are not a JSON object.");
        }
        return parsed as Dictionary<string, object?> ?? throw new NoteOperationException("The property definitions are not a JSON object.");
    }

    public static Dictionary<string, object?> Clone(Dictionary<string, object?>? value) =>
        value is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : (Dictionary<string, object?>)AppleJson.Clone(value)!;

    /// <summary><c>JSONSerialization.data(withJSONObject:options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])</c>.</summary>
    public static string Write(object value, string what)
    {
        try
        {
            return AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: false);
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new NoteOperationException($"This change would rewrite {what}, and Zerus on Windows can’t yet write it exactly as Zerus on Mac or iPhone would ({error.Message}). Use Zerus on Mac or iPhone for this change for now.");
        }
    }

    /// <summary>The text to store: the original bytes when the object is
    /// unchanged (NSDictionary.isEqual), else a pretty rewrite.</summary>
    public static string? Result(string? original, Dictionary<string, object?>? current, bool dropEmptyWhenAbsent)
    {
        var initial = Parse(original);
        if (initial is not null && AppleJson.Same(current, initial))
        {
            return original;
        }
        if (original is null && (current is null || (dropEmptyWhenAbsent && current.Count == 0)))
        {
            return null;
        }
        return Write(current ?? new Dictionary<string, object?>(StringComparer.Ordinal), "the folder property definitions");
    }

    public static List<object?> Array(IEnumerable<Dictionary<string, object?>> items) => items.Cast<object?>().ToList();
}
