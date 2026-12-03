using System.Security.Cryptography;
using System.Text;

namespace Zerus.Core.Bulk;

/// <summary>A property definition with every field the bulk receipt's
/// definition key covers (<c>NativePropertyDefinition</c>).</summary>
public sealed record BulkDefinition(
    string Name,
    PropertyType Type,
    string TypeName,
    string Owner,
    IReadOnlyList<string> Options,
    bool Multiple,
    bool Hidden,
    string? RelationTypeKey,
    bool RelationMultiple,
    string? RelationPairId,
    bool RelationInverseHidden)
{
    public string Id => Name.ToLowerInvariant();

    internal PropertyDefinition Property => new(Name, Type, Owner, Options, Multiple, Hidden);

    /// <summary><c>bulkDefinitionKey</c>: SHA-256 of the <c>JSONEncoder</c>
    /// array of the definition's fields.</summary>
    internal string Key()
    {
        var raw = new[]
        {
            Name, TypeName, Owner, Bool(Multiple), Bool(Hidden), RelationTypeKey ?? string.Empty, Bool(RelationMultiple), RelationPairId ?? string.Empty, Bool(RelationInverseHidden),
        }.Concat(Options);
        var json = "[" + string.Join(",", raw.Select(item => RecordJson.String(item))) + "]";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static string Bool(bool value) => value ? "true" : "false";
}

/// <summary><c>NativeSchemaSnapshot.checkedEffective</c> over
/// <c>.zerus/properties.json</c> with the complete definition fields.</summary>
public sealed class BulkSchema
{
    private readonly Dictionary<string, object?>? _owners;

    public BulkSchema(byte[]? bytes)
    {
        Bytes = bytes;
        if (bytes is null)
        {
            return;
        }
        try
        {
            _owners = AppleJson.Parse(bytes) as Dictionary<string, object?>;
        }
        catch (System.Text.Json.JsonException)
        {
            _owners = null;
        }
        if (_owners is null)
        {
            Error = "The property definitions are not a valid JSON object.";
        }
    }

    public byte[]? Bytes { get; }

    internal string? Error { get; }

    /// <summary>Effective definitions for a note path; refuses an unreadable
    /// schema or duplicate names in one owner.</summary>
    public List<BulkDefinition> Effective(string notePath)
    {
        if (Error is not null)
        {
            throw new NoteOperationException(Error);
        }
        var result = new List<BulkDefinition>();
        if (_owners is null)
        {
            return result;
        }
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var parts = logical.Split('/', StringSplitOptions.RemoveEmptyEntries)[..^1].Take(8).ToArray();
        var owners = parts.Length == 0 ? [string.Empty] : Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count))).ToList();
        foreach (var owner in owners)
        {
            if (!_owners.TryGetValue(owner, out var raw))
            {
                continue;
            }
            var label = owner.Length == 0 ? "Vault root" : owner;
            if (AppleJson.Objects(raw) is not { } items)
            {
                throw new NoteOperationException($"The property definitions for {label} are invalid.");
            }
            var definitions = items.Select(item => Decoded(item, owner)).ToList();
            if (definitions.Select(definition => definition.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
            {
                throw new NoteOperationException($"{label} has duplicate definitions. Resolve them before changing relations.");
            }
            foreach (var definition in definitions)
            {
                var index = result.FindIndex(existing => existing.Id == definition.Id);
                if (index >= 0) result[index] = definition;
                else result.Add(definition);
            }
        }
        return result;
    }

    private static readonly string[] TextKeys = ["relationTypeKey", "relationPairId"];
    private static readonly string[] FlagKeys = ["relationMultiple", "relationHidden", "relationInverseHidden"];

    private static BulkDefinition Decoded(Dictionary<string, object?> raw, string owner)
    {
        if (raw.GetValueOrDefault("name") is not string name || raw.GetValueOrDefault("type") is not string type)
        {
            throw new NoteOperationException("A property definition is missing its name or type.");
        }
        if (type == "relation"
            && (TextKeys.Any(key => raw.TryGetValue(key, out var value) && value is not null and not string)
                || FlagKeys.Any(key => raw.TryGetValue(key, out var value) && value is not null and not bool)))
        {
            throw new NoteOperationException($"The {name} relation has unsupported settings and is preserved without changes.");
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
        var options = raw.GetValueOrDefault("listOptions") is List<object?> list && list.All(item => item is string) ? list.Cast<string>().ToList() : [];
        var pair = raw.GetValueOrDefault("relationPairId") as string;
        return new BulkDefinition(
            name,
            kind,
            kind == PropertyType.Unsupported ? "unsupported" : type,
            owner,
            options,
            raw.GetValueOrDefault("listMultiple") is true,
            raw.GetValueOrDefault("relationHidden") is true,
            raw.GetValueOrDefault("relationTypeKey") as string,
            raw.GetValueOrDefault("relationMultiple") is true,
            string.IsNullOrEmpty(pair) ? null : pair,
            raw.GetValueOrDefault("relationInverseHidden") is true);
    }
}
