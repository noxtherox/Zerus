using System.Text;
using System.Text.Json;

namespace Zerus.Core;

public enum PropertyKind
{
    Text,
    Number,
    Boolean,
    List,
}

/// <summary>A flat frontmatter value (Rust <c>PropertyValue</c>).</summary>
public sealed record PropertyValue
{
    private PropertyValue(PropertyKind kind) => Kind = kind;

    public PropertyKind Kind { get; }
    public string? Text { get; private init; }
    public double Number { get; private init; }
    public bool Boolean { get; private init; }
    public IReadOnlyList<string> Items { get; private init; } = [];

    public static PropertyValue FromString(string value) => new(PropertyKind.Text) { Text = value };
    public static PropertyValue FromNumber(double value) => new(PropertyKind.Number) { Number = value };
    public static PropertyValue FromBoolean(bool value) => new(PropertyKind.Boolean) { Boolean = value };
    public static PropertyValue FromList(IEnumerable<string> items) => new(PropertyKind.List) { Items = items.ToArray() };

    public bool Equals(PropertyValue? other) =>
        other is not null
        && Kind == other.Kind
        && Text == other.Text
        && Number.Equals(other.Number)
        && Boolean == other.Boolean
        && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Kind, Text, Number, Boolean, Items.Count);

    public override string ToString() => Kind switch
    {
        PropertyKind.Text => Text ?? string.Empty,
        PropertyKind.Number => Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        PropertyKind.Boolean => Boolean ? "true" : "false",
        _ => string.Join(", ", Items),
    };
}

/// <summary>Port of <c>zerus-core/src/frontmatter.rs</c>.</summary>
public static class Frontmatter
{
    internal static int BomPrefixLength(string content)
    {
        var index = 0;
        while (index < content.Length && content[index] == '﻿')
        {
            index++;
        }
        return index;
    }

    /// <summary>Returns the raw frontmatter (or null) and the body. An
    /// unterminated header is treated as body text.</summary>
    private static (string? Raw, string Body) Split(string content)
    {
        var prefix = BomPrefixLength(content);
        var logical = content[prefix..];
        int opening;
        if (logical.StartsWith("---\r\n", StringComparison.Ordinal))
        {
            opening = prefix + 5;
        }
        else if (logical.StartsWith("---\n", StringComparison.Ordinal))
        {
            opening = prefix + 4;
        }
        else
        {
            return (null, logical);
        }

        var cursor = opening;
        while (cursor <= content.Length)
        {
            var newline = content.IndexOf('\n', cursor);
            var next = newline < 0 ? content.Length : newline + 1;
            var end = next == content.Length ? content.Length : next - 1;
            var line = content[cursor..end].TrimEnd('\r');
            if (line.TrimEnd() is "---" or "...")
            {
                var body = next < content.Length || content.EndsWith('\n') ? content[next..] : string.Empty;
                return (content[opening..cursor], body);
            }
            if (next >= content.Length)
            {
                break;
            }
            cursor = next;
        }
        return (null, logical);
    }

    internal static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
        {
            return TryDecodeJsonString(value) ?? value[1..^1];
        }
        if (value.Length >= 2 && value.StartsWith('\'') && value.EndsWith('\''))
        {
            return value[1..^1];
        }
        return value;
    }

    private static string? TryDecodeJsonString(string value)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(value));
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return null;
            }
            var decoded = reader.GetString();
            return reader.Read() ? null : decoded;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A hash starts a YAML comment only outside quoted scalar/list tokens.</summary>
    internal static string WithoutComment(string value)
    {
        char? quote = null;
        var escaped = false;
        var previousWhitespace = true;
        var tokenStart = true;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (escaped)
            {
                escaped = false;
            }
            else if (quote is { } current)
            {
                if (current == '"' && character == '\\')
                {
                    escaped = true;
                }
                else if (character == current)
                {
                    if (current == '\'' && index + 1 < value.Length && value[index + 1] == '\'')
                    {
                        index++;
                    }
                    else
                    {
                        quote = null;
                        tokenStart = false;
                    }
                }
            }
            else if (character == '#' && previousWhitespace)
            {
                return value[..index].TrimEnd();
            }
            else if (character is '"' or '\'' && tokenStart)
            {
                quote = character;
            }
            else if (character is '[' or ',')
            {
                tokenStart = true;
            }
            else if (!char.IsWhiteSpace(character))
            {
                tokenStart = false;
            }
            previousWhitespace = char.IsWhiteSpace(character);
        }
        return value.TrimEnd();
    }

    private static PropertyValue Scalar(string value)
    {
        value = value.Trim();
        if (RustText.EqualsIgnoreAsciiCase(value, "true")) return PropertyValue.FromBoolean(true);
        if (RustText.EqualsIgnoreAsciiCase(value, "false")) return PropertyValue.FromBoolean(false);
        if (RustText.TryParseRustFloat(value, out var number)) return PropertyValue.FromNumber(number);
        return PropertyValue.FromString(Unquote(value));
    }

    public static string NoteBody(string content) => Split(content).Body;

    public static SortedDictionary<string, PropertyValue> NoteProperties(string content)
    {
        var properties = new SortedDictionary<string, PropertyValue>(ScalarOrdinalComparer.Instance);
        var raw = Split(content).Raw;
        if (raw is null)
        {
            return properties;
        }
        var lines = RustText.Lines(raw);
        var index = 0;
        while (index < lines.Count)
        {
            if (!RustText.SplitOnce(lines[index], ':', out var rawKey, out var rawValue))
            {
                index++;
                continue;
            }
            var key = rawKey.Trim();
            if (key.Length == 0 || RustText.StartsWithWhitespace(rawKey))
            {
                index++;
                continue;
            }
            var value = WithoutComment(rawValue).Trim();
            if (value.Length == 0)
            {
                var items = new List<string>();
                var cursor = index + 1;
                while (cursor < lines.Count)
                {
                    var trimmed = lines[cursor].TrimStart();
                    if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
                    {
                        break;
                    }
                    items.Add(Unquote(WithoutComment(trimmed[2..])));
                    cursor++;
                }
                if (items.Count > 0)
                {
                    properties[key] = PropertyValue.FromList(items);
                    index = cursor;
                    continue;
                }
            }
            else if (value.StartsWith('[') && value.EndsWith(']'))
            {
                var items = value[1..^1]
                    .Split(',')
                    .Select(Unquote)
                    .Where(item => item.Length > 0);
                properties[key] = PropertyValue.FromList(items);
                index++;
                continue;
            }
            properties[key] = Scalar(value);
            index++;
        }
        return properties;
    }

    public static string NoteTitle(string content, string fallback)
    {
        foreach (var line in RustText.Lines(NoteBody(content)))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }
            var title = trimmed.TrimStart('#').Trim();
            return title.Length > 0 ? title : fallback;
        }
        return fallback;
    }
}
