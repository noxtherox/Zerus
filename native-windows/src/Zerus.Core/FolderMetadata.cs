using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zerus.Core;

/// <summary>
/// Port of <c>MacFolderMetadata</c> (native-macos/Sources/MacFolderMetadata.swift),
/// the production macOS app's editor for the folder-keyed files
/// <c>.zerus/properties.json</c>, <c>type-icons.json</c>, <c>views.json</c> and
/// <c>saved-views.json</c>. It edits JSON tokens in place instead of
/// re-serializing, so every byte that is not renamed, removed or restored stays
/// exactly as it was. Keys compare by their UTF-8 bytes (ordinal here).
/// </summary>
internal sealed class FolderMetadata
{
    internal enum Kind { Object, Array, String, Scalar }

    internal sealed record Member(string Key, int KeyStart, int KeyEnd, Node Value);

    internal sealed record Node(int Start, int End, Kind Kind, IReadOnlyList<Member> Members, IReadOnlyList<Node> Items, string Text);

    private const string Unsupported = "Folder settings use an unsupported format. Their original file is preserved.";

    public byte[] Bytes { get; }
    public IReadOnlyList<Member> Members { get; }
    private readonly int _close;

    public FolderMetadata(byte[] bytes)
    {
        Bytes = bytes;
        var parser = new Parser(bytes);
        var root = parser.Document();
        Members = root.Members;
        _close = root.End - 1;
    }

    private sealed class Parser(byte[] raw)
    {
        private int _i = raw.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]) ? 3 : 0;

        private static NoteOperationException Fail() => new(Unsupported);

        public Node Document()
        {
            var root = Value(0);
            Space();
            if (_i != raw.Length || root.Kind != Kind.Object)
            {
                throw Fail();
            }
            return root;
        }

        private void Space()
        {
            while (_i < raw.Length && raw[_i] is 9 or 10 or 13 or 32) _i++;
        }

        private (string Text, int Start, int End) String()
        {
            var start = _i;
            if (_i >= raw.Length || raw[_i] != 34) throw Fail();
            _i++;
            while (_i < raw.Length)
            {
                if (raw[_i] == 34)
                {
                    _i++;
                    try
                    {
                        var reader = new Utf8JsonReader(raw.AsSpan(start, _i - start));
                        reader.Read();
                        return (reader.GetString()!, start, _i);
                    }
                    catch (Exception error) when (error is JsonException or InvalidOperationException)
                    {
                        throw Fail();
                    }
                }
                _i += raw[_i] == 92 ? 2 : 1;
            }
            throw Fail();
        }

        private Node Value(int depth)
        {
            if (depth >= 64) throw Fail();
            Space();
            var start = _i;
            if (_i >= raw.Length) throw Fail();
            if (raw[_i] == 34)
            {
                var (text, s, e) = String();
                return new Node(s, e, Kind.String, [], [], text);
            }
            if (raw[_i] == 123)
            {
                _i++;
                Space();
                var members = new List<Member>();
                while (_i < raw.Length && raw[_i] != 125)
                {
                    var (key, ks, ke) = String();
                    Space();
                    if (_i >= raw.Length || raw[_i] != 58) throw Fail();
                    _i++;
                    members.Add(new Member(key, ks, ke, Value(depth + 1)));
                    Space();
                    if (_i < raw.Length && raw[_i] == 44)
                    {
                        _i++;
                        Space();
                        if (_i >= raw.Length || raw[_i] == 125) throw Fail();
                    }
                    else break;
                }
                if (_i >= raw.Length || raw[_i] != 125) throw Fail();
                _i++;
                return new Node(start, _i, Kind.Object, members, [], string.Empty);
            }
            if (raw[_i] == 91)
            {
                _i++;
                Space();
                var items = new List<Node>();
                while (_i < raw.Length && raw[_i] != 93)
                {
                    items.Add(Value(depth + 1));
                    Space();
                    if (_i < raw.Length && raw[_i] == 44)
                    {
                        _i++;
                        Space();
                        if (_i >= raw.Length || raw[_i] == 93) throw Fail();
                    }
                    else break;
                }
                if (_i >= raw.Length || raw[_i] != 93) throw Fail();
                _i++;
                return new Node(start, _i, Kind.Array, [], items, string.Empty);
            }
            while (_i < raw.Length && raw[_i] is not (9 or 10 or 13 or 32 or 44 or 125 or 93)) _i++;
            try
            {
                using var token = JsonDocument.Parse(raw.AsMemory(start, _i - start));
                if (token.RootElement.ValueKind is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null)) throw Fail();
            }
            catch (JsonException)
            {
                throw Fail();
            }
            return new Node(start, _i, Kind.Scalar, [], [], Encoding.UTF8.GetString(raw, start, _i - start));
        }
    }

    public static bool Owns(string key, string folder) => key == folder || key.StartsWith(folder + "/", StringComparison.Ordinal);

    public static bool Equal(Node a, Node b)
    {
        switch (a.Kind, b.Kind)
        {
            case (Kind.String, Kind.String):
                return a.Text == b.Text;
            case (Kind.Scalar, Kind.Scalar):
                if (a.Text == b.Text) return true;
                return Number(a.Text) is { } x && x == Number(b.Text);
            case (Kind.Array, Kind.Array):
                return a.Items.Count == b.Items.Count && a.Items.Zip(b.Items).All(pair => Equal(pair.First, pair.Second));
            case (Kind.Object, Kind.Object):
                if (a.Members.Count != b.Members.Count) return false;
                var remaining = b.Members.ToList();
                foreach (var member in a.Members)
                {
                    var index = remaining.FindIndex(other => other.Key == member.Key);
                    if (index < 0 || !Equal(member.Value, remaining[index].Value)) return false;
                    remaining.RemoveAt(index);
                }
                return true;
            default:
                return false;
        }
    }

    /// <summary>A normalized decimal spelling (<c>digits e scale</c>) that
    /// equates numbers without a floating-point round trip.</summary>
    internal static string? Number(string token)
    {
        if (token.Length == 0 || !(token[0] == '-' || char.IsAsciiDigit(token[0]))) return null;
        var text = token.ToLowerInvariant();
        var negative = false;
        if (text[0] == '-')
        {
            negative = true;
            text = text[1..];
        }
        var parts = text.Split('e');
        if (parts.Length > 2) return null;
        long exponent = 0;
        if (parts.Length == 2 && !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent)) return null;
        var mantissa = parts[0];
        var fraction = mantissa.Split('.');
        var digits = mantissa.Replace(".", string.Empty, StringComparison.Ordinal).TrimStart('0');
        if (digits.Length == 0) return "0";
        long scale;
        try
        {
            scale = checked(exponent - (fraction.Length == 2 ? fraction[1].Length : 0));
            while (digits.EndsWith('0'))
            {
                scale = checked(scale + 1);
                digits = digits[..^1];
            }
        }
        catch (OverflowException)
        {
            return null;
        }
        return (negative ? "-" : string.Empty) + digits + "e" + scale.ToString(CultureInfo.InvariantCulture);
    }

    private Node Root => new(0, 0, Kind.Object, Members, [], string.Empty);

    public bool Equivalent(FolderMetadata other) => Equal(Root, other.Root);

    /// <summary>Removes every member owned by <paramref name="folder"/>,
    /// removing contiguous groups together so their commas cannot overlap.</summary>
    public byte[] Removing(string folder)
    {
        var result = Bytes.ToList();
        var groups = new List<(int Lower, int Upper)>();
        int? start = null;
        for (var index = 0; index <= Members.Count; index++)
        {
            if (index < Members.Count && Owns(Members[index].Key, folder))
            {
                start ??= index;
            }
            else if (start is { } first)
            {
                groups.Add((first, index));
                start = null;
            }
        }
        foreach (var (lower, end) in Enumerable.Reverse(groups))
        {
            int from, to;
            if (end < Members.Count)
            {
                (from, to) = (Members[lower].KeyStart, Members[end].KeyStart);
            }
            else if (lower > 0)
            {
                (from, to) = (Members[lower - 1].Value.End, Members[end - 1].Value.End);
            }
            else
            {
                (from, to) = (Members[0].KeyStart, Members[end - 1].Value.End);
            }
            result.RemoveRange(from, to - from);
        }
        return [.. result];
    }

    /// <summary>Renames <paramref name="source"/> and its descendants, and
    /// (for <c>properties.json</c>) relation <c>relationTypeKey</c> targets.</summary>
    public byte[] Renaming(string source, string destination, bool relations)
    {
        string Mapped(string key) => Owns(key, source) ? destination + key[source.Length..] : key;
        var edits = new List<(int Start, int End, byte[] Value)>();
        foreach (var member in Members)
        {
            var next = Mapped(member.Key);
            if (next != member.Key)
            {
                if (Members.Any(other => !Owns(other.Key, source) && FolderOperations.SameIgnoringCase(other.Key, next)))
                {
                    throw new NoteOperationException($"Folder metadata already exists at {next}. Resolve the collision before renaming.");
                }
                edits.Add((member.KeyStart, member.KeyEnd, Encoding.UTF8.GetBytes(RecordJson.String(next, escapeSlashes: false))));
            }
            if (relations && member.Value.Kind == Kind.Array)
            {
                foreach (var definition in member.Value.Items)
                {
                    if (definition.Kind != Kind.Object || !definition.Members.Any(field => field.Key == "type" && field.Value.Kind == Kind.String && field.Value.Text == "relation"))
                    {
                        continue;
                    }
                    foreach (var field in definition.Members.Where(field => field.Key == "relationTypeKey"))
                    {
                        if (field.Value.Kind == Kind.String && Mapped(field.Value.Text) != field.Value.Text)
                        {
                            edits.Add((field.Value.Start, field.Value.End, Encoding.UTF8.GetBytes(RecordJson.String(Mapped(field.Value.Text), escapeSlashes: false))));
                        }
                    }
                }
            }
        }
        var output = Bytes.ToList();
        foreach (var (s, e, value) in edits.OrderByDescending(edit => edit.Start))
        {
            output.RemoveRange(s, e - s);
            output.InsertRange(s, value);
        }
        return [.. output];
    }

    /// <summary>Adds back the members of <paramref name="original"/> owned by
    /// <paramref name="folder"/>, refusing a different current value.</summary>
    public byte[] Restoring(FolderMetadata original, string folder)
    {
        var additions = new List<byte[]>();
        foreach (var member in original.Members.Where(member => Owns(member.Key, folder)))
        {
            var current = Members.Where(other => other.Key == member.Key).ToList();
            if (current.Count > 1 || (current.Count == 1 && !Equal(current[0].Value, member.Value)))
            {
                throw new NoteOperationException($"Folder settings already exist for {member.Key}. Review them in File Explorer before restoring; current settings are preserved.");
            }
            if (current.Count == 0)
            {
                additions.Add(original.Bytes[member.KeyStart..member.Value.End]);
            }
        }
        var insertion = new List<byte>();
        for (var index = 0; index < additions.Count; index++)
        {
            if (Members.Count > 0 || index > 0) insertion.Add(44);
            insertion.AddRange(additions[index]);
        }
        var output = Bytes.ToList();
        output.InsertRange(Members.Count > 0 ? Members[^1].Value.End : _close, insertion);
        return [.. output];
    }

    /// <summary>
    /// <c>requiresNewReceipt</c>: the Mac writes a version 2 folder Trash
    /// record when <c>JSONSerialization</c> would not round-trip these bytes,
    /// and Zerus on iPhone reads only version 1. Foundation's round trip
    /// cannot be run here, so this answers conservatively: true unless every
    /// number is a plain integer of at most 18 digits, no object has two keys
    /// that are canonically equivalent, and no string uses a surrogate escape.
    /// </summary>
    public bool RequiresNewReceipt => !Plain(Root) || Bytes.AsSpan().IndexOf("\\u"u8) >= 0 && SurrogateEscape();

    private bool SurrogateEscape()
    {
        var text = Encoding.UTF8.GetString(Bytes);
        for (var index = text.IndexOf("\\u", StringComparison.Ordinal); index >= 0 && index + 6 <= text.Length; index = text.IndexOf("\\u", index + 2, StringComparison.Ordinal))
        {
            if (text[index + 2] is 'd' or 'D' && text[index + 3] is >= '8' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')
            {
                return true;
            }
        }
        return false;
    }

    private static bool Plain(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Scalar:
                var t = node.Text;
                var digits = t.StartsWith('-') ? t[1..] : t;
                return t is "true" or "false" or "null" || (digits.Length is > 0 and <= 18 && digits.All(char.IsAsciiDigit));
            case Kind.Array:
                return node.Items.All(Plain);
            case Kind.Object:
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in node.Members)
                {
                    string normalized;
                    try
                    {
                        normalized = member.Key.Normalize(NormalizationForm.FormC);
                    }
                    catch (ArgumentException)
                    {
                        return false;
                    }
                    if (!keys.Add(normalized) || !Plain(member.Value)) return false;
                }
                return true;
            default:
                return true;
        }
    }
}
