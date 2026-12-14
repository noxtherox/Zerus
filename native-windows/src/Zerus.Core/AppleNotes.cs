using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>Swift character-set helpers used by the Apple-app ports.</summary>
internal static class AppleText
{
    /// <summary><c>CharacterSet.whitespaces</c>: Zs and tab.</summary>
    public static bool IsWhitespace(char c) => c == '\t' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary><c>CharacterSet.newlines</c>.</summary>
    public static bool IsNewline(char c) => c is '\n' or '\v' or '\f' or '\r' or '\u0085' or '\u2028' or '\u2029';

    public static string TrimWhitespace(string value) => Trim(value, IsWhitespace);

    public static string TrimNewlines(string value) => Trim(value, IsNewline);

    public static string TrimWhitespaceAndNewlines(string value) => Trim(value, c => IsWhitespace(c) || IsNewline(c) || char.IsWhiteSpace(c));

    private static string Trim(string value, Func<char, bool> predicate)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && predicate(value[start])) start++;
        while (end > start && predicate(value[end - 1])) end--;
        return value[start..end];
    }

    /// <summary>Swift <c>hasPrefix</c>, which compares whole grapheme clusters.</summary>
    public static bool HasGraphemePrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal)
        && (value.Length == prefix.Length || StringInfo.GetNextTextElementLength(value, prefix.Length - 1) == 1);

    /// <summary><c>NSString.deletingPathExtension</c> for vault paths.</summary>
    public static string DeletingPathExtension(string path)
    {
        var slash = path.LastIndexOf('/');
        var dot = path.LastIndexOf('.');
        return dot > slash + 1 ? path[..dot] : path;
    }

    /// <summary><c>NSString.pathExtension</c> for vault paths ("" when none).</summary>
    public static string PathExtension(string path)
    {
        var slash = path.LastIndexOf('/');
        var dot = path.LastIndexOf('.');
        return dot > slash + 1 ? path[(dot + 1)..] : string.Empty;
    }

    /// <summary><c>NSString.deletingLastPathComponent</c> for vault paths.</summary>
    public static string Folder(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    /// <summary><c>String.removingPercentEncoding</c>: null for a malformed
    /// escape or bytes that are not UTF-8.</summary>
    public static string? PercentDecode(string value)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }
        var bytes = new List<byte>(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            if (value[index] == '%')
            {
                if (index + 2 >= value.Length || !char.IsAsciiHexDigit(value[index + 1]) || !char.IsAsciiHexDigit(value[index + 2]))
                {
                    return null;
                }
                bytes.Add(byte.Parse(value.AsSpan(index + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                index += 3;
                continue;
            }
            var next = value.IndexOf('%', index);
            if (next < 0) next = value.Length;
            bytes.AddRange(Encoding.UTF8.GetBytes(value[index..next]));
            index = next;
        }
        try
        {
            return NoteEdit.Utf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Percent-encodes every scalar outside <paramref name="allowed"/>
    /// as uppercase UTF-8 escapes (<c>addingPercentEncoding</c>).</summary>
    public static string PercentEncode(string value, Func<Rune, bool> allowed)
    {
        var builder = new StringBuilder(value.Length);
        Span<byte> buffer = stackalloc byte[4];
        foreach (var rune in value.EnumerateRunes())
        {
            if (allowed(rune))
            {
                builder.Append(rune.ToString());
                continue;
            }
            var count = rune.EncodeToUtf8(buffer);
            for (var index = 0; index < count; index++)
            {
                builder.Append('%').Append(buffer[index].ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }

    /// <summary><c>CharacterSet.alphanumerics</c>: L*, M* and N*.</summary>
    public static bool IsAlphanumeric(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber => true,
        _ => false,
    };

    /// <summary>Locale-aware case-insensitive equality
    /// (<c>localizedCaseInsensitiveCompare</c> / <c>caseInsensitiveCompare</c>).</summary>
    public static bool EqualsIgnoringCase(string left, string right) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(left, right, CompareOptions.IgnoreCase) == 0;
}

internal enum AppleValueKind
{
    Text,
    Number,
    Checkbox,
    List,
}

internal sealed record AppleValue(AppleValueKind Kind, string Text, IReadOnlyList<string> Items)
{
    public static AppleValue FromText(string text) => new(AppleValueKind.Text, text, []);

    public static AppleValue FromList(IReadOnlyList<string> items) => new(AppleValueKind.List, string.Empty, items.ToList());

    public string Display => Kind == AppleValueKind.List ? string.Join(", ", Items) : Text;

    /// <summary><c>NativePropertyValue.yaml</c>: text is JSON-quoted (a JSON
    /// string is also a YAML double-quoted string).</summary>
    public string Yaml => Kind switch
    {
        AppleValueKind.Text => AppleFrontmatter.JsonQuote(Text),
        AppleValueKind.List => "[" + string.Join(", ", Items.Select(AppleFrontmatter.JsonQuote)) + "]",
        _ => Text,
    };

    /// <summary>Swift enum equality (the record's own equality compares the
    /// list by reference).</summary>
    public bool SameAs(AppleValue? other) =>
        other is not null && other.Kind == Kind && other.Text == Text && other.Items.SequenceEqual(Items, StringComparer.Ordinal);
}

internal sealed record AppleEntry(string Key, AppleValue? Value, int Start, int Length, string Comment);

/// <summary>
/// Port of <c>NativeFrontmatter</c> (native-ios/Sources/NoteProperties.swift):
/// tracks the original ranges of a YAML header so a new key is inserted just
/// before the closing <c>---</c> without reserializing anything else. Values
/// it cannot represent (nested YAML, duplicate keys) read as null.
/// </summary>
internal sealed partial class AppleFrontmatter
{
    private readonly List<AppleEntry> _entries = [];

    public AppleFrontmatter(string content)
    {
        Content = content;
        var prefix = 0;
        while (prefix < content.Length && content[prefix] == '\uFEFF') prefix++;
        BomLength = prefix;
        var logical = content.AsSpan(prefix);
        Newline = logical.StartsWith("---\r\n", StringComparison.Ordinal)
            || (!logical.StartsWith("---\n", StringComparison.Ordinal) && logical.IndexOf("\r\n", StringComparison.Ordinal) >= 0)
            ? "\r\n"
            : "\n";
        HeaderLength = ClosingOffset = prefix;
        var opening = "---" + Newline;
        if (!logical.StartsWith(opening, StringComparison.Ordinal))
        {
            return;
        }
        var lines = new List<(string Text, int Start, int Length)>();
        var offset = prefix + opening.Length;
        var closing = -1;
        var closingLength = 0;
        while (offset < content.Length)
        {
            var end = content.IndexOf('\n', offset);
            var length = end < 0 ? content.Length - offset : end + 1 - offset;
            var raw = AppleText.TrimNewlines(content.Substring(offset, length));
            if (AppleText.TrimWhitespace(raw) is "---" or "..." && !raw.StartsWith(' ') && !raw.StartsWith('\t'))
            {
                closing = offset;
                closingLength = length;
                break;
            }
            lines.Add((raw, offset, length));
            offset += length;
        }
        if (closing < 0)
        {
            return;
        }
        ClosingOffset = closing;
        HeaderLength = closing + closingLength;
        ParseEntries(lines);
    }

    public string Content { get; }
    public int BomLength { get; }
    public int HeaderLength { get; }
    public int ClosingOffset { get; }
    public string Newline { get; }
    public bool HasHeader => HeaderLength > BomLength;
    public IReadOnlyList<AppleEntry> Entries => _entries;

    public AppleEntry? Entry(string key) => _entries.FirstOrDefault(entry => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary><c>setting(key, value: .text(value))</c> for a key the note
    /// does not have yet: a JSON-quoted line before the closing
    /// <c>---</c>, or a new header when there is none.</summary>
    public string InsertingText(string key, string value)
    {
        if (Entry(key) is not null)
        {
            throw new InvalidOperationException("The key already exists.");
        }
        var line = key + ": " + JsonQuote(value) + Newline;
        return HasHeader
            ? Content.Insert(ClosingOffset, line)
            : Content[..BomLength] + "---" + Newline + line + "---" + Newline + Content[HeaderLength..];
    }

    /// <summary><c>setting(key, value:)</c>: replaces an existing entry's
    /// lines (keeping its spelling and trailing comment), removes it when
    /// <paramref name="value"/> is null, or inserts a new line before the
    /// closing <c>---</c> (adding a header when there is none).</summary>
    public string Setting(string key, AppleValue? value)
    {
        if (!PropertyKeyPattern().IsMatch(key))
        {
            throw new NoteOperationException("Use a property name of up to 60 letters, numbers, spaces, dots, hyphens or underscores.");
        }
        if (value is { Kind: AppleValueKind.Number } number
            && (!NumberPattern().IsMatch(number.Text) || !double.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed)))
        {
            throw new NoteOperationException("Enter a valid finite number, using a dot for decimals.");
        }
        if (Entry(key) is { } existing)
        {
            if (existing.Value is null)
            {
                throw new NoteOperationException("This field uses complex or duplicate YAML. Its original contents are preserved; edit it with your desktop YAML editor.");
            }
            if (existing.Value.SameAs(value))
            {
                return Content;
            }
            var replacement = value is not null
                ? PropertyLine(existing.Key, value, existing.Comment)
                : existing.Comment.Length == 0 ? string.Empty : AppleText.TrimWhitespace(existing.Comment) + Newline;
            return Content[..existing.Start] + replacement + Content[(existing.Start + existing.Length)..];
        }
        if (value is null)
        {
            return Content;
        }
        var line = PropertyLine(key, value, string.Empty);
        return HasHeader
            ? Content.Insert(ClosingOffset, line)
            : Content[..BomLength] + "---" + Newline + line + "---" + Newline + Content[HeaderLength..];
    }

    /// <summary>Lists with a comma in any item use the block-list form older
    /// desktop readers need.</summary>
    private string PropertyLine(string key, AppleValue value, string comment)
    {
        if (value.Kind == AppleValueKind.List && value.Items.Any(item => item.Contains(',', StringComparison.Ordinal)))
        {
            var annotation = AppleText.TrimWhitespace(comment);
            var prefix = annotation.Length == 0 ? string.Empty : annotation + Newline;
            return prefix + key + ":" + Newline + string.Join(Newline, value.Items.Select(item => "  - " + JsonQuote(item))) + Newline;
        }
        return key + ": " + value.Yaml + comment + Newline;
    }

    /// <summary>Foundation <c>JSONEncoder</c> string output (slashes escaped).</summary>
    internal static string JsonQuote(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '/' => "\\/",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }
        return builder.Append('"').ToString();
    }

    private void ParseEntries(List<(string Text, int Start, int Length)> lines)
    {
        var index = 0;
        while (index < lines.Count)
        {
            var (line, start, _) = lines[index];
            var match = KeyPattern().Match(line);
            if (!match.Success)
            {
                index++;
                continue;
            }
            var key = match.Groups[1].Value;
            var (scalar, comment) = StripComment(match.Groups[2].Value);
            var next = index + 1;
            while (next < lines.Count)
            {
                var candidate = lines[next].Text;
                if (Continues(candidate))
                {
                    next++;
                    continue;
                }
                if (candidate.Length == 0 || candidate.StartsWith('#'))
                {
                    var lookahead = next + 1;
                    while (lookahead < lines.Count && (lines[lookahead].Text.Length == 0 || lines[lookahead].Text.StartsWith('#'))) lookahead++;
                    if (lookahead < lines.Count && Continues(lines[lookahead].Text))
                    {
                        next = lookahead + 1;
                        continue;
                    }
                }
                break;
            }
            AppleValue? value = null;
            if (next > index + 1)
            {
                if (scalar.Length == 0)
                {
                    var values = new List<string>();
                    var valid = true;
                    int? indentation = null;
                    for (var child = index + 1; child < next; child++)
                    {
                        var text = lines[child].Text;
                        var item = AppleText.TrimWhitespace(text);
                        var leading = text.Length - text.TrimStart(' ').Length;
                        if (indentation is { } expected && expected != leading)
                        {
                            valid = false;
                            break;
                        }
                        indentation = leading;
                        if (!item.StartsWith("- ", StringComparison.Ordinal) || Scalar(item[2..]) is not { } parsed)
                        {
                            valid = false;
                            break;
                        }
                        values.Add(parsed.Display);
                    }
                    if (valid)
                    {
                        value = new AppleValue(AppleValueKind.List, string.Empty, values);
                    }
                }
            }
            else
            {
                value = Value(scalar);
            }
            var last = lines[next - 1];
            _entries.Add(new AppleEntry(key, value, start, last.Start + last.Length - start, comment));
            index = next;
        }
        var duplicates = _entries.GroupBy(entry => entry.Key.ToLowerInvariant()).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        for (var i = 0; i < _entries.Count; i++)
        {
            if (duplicates.Contains(_entries[i].Key.ToLowerInvariant()))
            {
                _entries[i] = _entries[i] with { Value = null };
            }
        }
    }

    private static bool Continues(string line) =>
        line.StartsWith(' ') || line.StartsWith('\t') || line.StartsWith("- ", StringComparison.Ordinal);

    private static (string Scalar, string Comment) StripComment(string text)
    {
        char? quote = null;
        char? previous = null;
        var escaped = false;
        var startsToken = true;
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (escaped)
            {
                escaped = false;
                previous = c;
                continue;
            }
            if (c == '\\' && quote == '"')
            {
                escaped = true;
            }
            else if (quote is { } current && c == current)
            {
                if (current == '\'' && index + 1 < text.Length && text[index + 1] == '\'')
                {
                    escaped = true;
                }
                else
                {
                    quote = null;
                    startsToken = false;
                }
            }
            else if (quote is not null)
            {
                // Literal punctuation inside a quoted value.
            }
            else if (c is '"' or '\'' && startsToken)
            {
                quote = c;
            }
            else if (c == '#' && (previous is null || char.IsWhiteSpace(previous.Value)))
            {
                return (AppleText.TrimWhitespace(text[..index]), " " + text[index..]);
            }
            else if (c is '[' or ',')
            {
                startsToken = true;
            }
            else if (!char.IsWhiteSpace(c))
            {
                startsToken = false;
            }
            previous = c;
        }
        return (AppleText.TrimWhitespace(text), string.Empty);
    }

    private static AppleValue? Value(string text)
    {
        if (!text.StartsWith('['))
        {
            return Scalar(text);
        }
        if (!text.EndsWith(']') || text.Length < 2)
        {
            return null;
        }
        var inner = text[1..^1];
        if (AppleText.TrimWhitespace(inner).Length == 0)
        {
            return new AppleValue(AppleValueKind.List, string.Empty, []);
        }
        var values = new List<string>();
        var token = new StringBuilder();
        char? quote = null;
        var escaped = false;
        for (var index = 0; index < inner.Length; index++)
        {
            var c = inner[index];
            if (escaped)
            {
                token.Append(c);
                escaped = false;
                continue;
            }
            if (c == '\\' && quote == '"')
            {
                token.Append(c);
                escaped = true;
                continue;
            }
            if (quote is { } current)
            {
                token.Append(c);
                if (c == current)
                {
                    if (current == '\'' && index + 1 < inner.Length && inner[index + 1] == '\'') escaped = true;
                    else quote = null;
                }
                continue;
            }
            if (c is '"' or '\'' && AppleText.TrimWhitespace(token.ToString()).Length == 0)
            {
                quote = c;
                token.Append(c);
            }
            else if (c == ',')
            {
                if (Scalar(token.ToString()) is not { } item) return null;
                values.Add(item.Display);
                token.Clear();
            }
            else
            {
                token.Append(c);
            }
        }
        if (quote is not null || Scalar(token.ToString()) is not { } final)
        {
            return null;
        }
        values.Add(final.Display);
        return new AppleValue(AppleValueKind.List, string.Empty, values);
    }

    private static AppleValue? Scalar(string raw)
    {
        var text = AppleText.TrimWhitespace(raw);
        if (text.StartsWith('"'))
        {
            return DecodeJsonString(text) is { } decoded ? AppleValue.FromText(decoded) : null;
        }
        if (text.StartsWith('\''))
        {
            if (text.Length < 2 || !text.EndsWith('\''))
            {
                return null;
            }
            var inner = text[1..^1];
            return inner.Replace("''", string.Empty, StringComparison.Ordinal).Contains('\'', StringComparison.Ordinal)
                ? null
                : AppleValue.FromText(inner.Replace("''", "'", StringComparison.Ordinal));
        }
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return new AppleValue(AppleValueKind.Checkbox, text.ToLowerInvariant(), []);
        }
        if (NumberPattern().IsMatch(text))
        {
            return new AppleValue(AppleValueKind.Number, text, []);
        }
        return UnsupportedPattern().IsMatch(text) ? null : AppleValue.FromText(text);
    }

    private static string? DecodeJsonString(string text)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text));
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return null;
            }
            var value = reader.GetString();
            return reader.Read() ? null : value;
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

    [GeneratedRegex(@"^([A-Za-z0-9_][A-Za-z0-9_ .-]*?)\s*:\s?(.*)$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_ .-]{0,59}$")]
    private static partial Regex PropertyKeyPattern();

    [GeneratedRegex(@"^-?\d+(\.\d+)?$")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^(?:[&*!|>{}\[\]@`]|null$|~$)|:\s", RegexOptions.IgnoreCase)]
    private static partial Regex UnsupportedPattern();
}

/// <summary>Port of the parts of <c>NoteDocument</c> that moves and renames
/// read: the header/body split, title, stable identity and Trash state.</summary>
internal sealed class AppleNote(string path, string content)
{
    private AppleFrontmatter? _frontmatter;
    private string? _title;

    public string Path { get; } = path;
    public string Content { get; } = content;
    public AppleFrontmatter Frontmatter => _frontmatter ??= new AppleFrontmatter(Content);
    public string Header => Content[..Frontmatter.HeaderLength];
    public string Body => Content[Frontmatter.HeaderLength..];
    public bool Trashed => Path.StartsWith(".trash/", StringComparison.Ordinal);
    public string? StableId => Property("zerus-id");

    /// <summary>The first body line starting with "# ", else the file name
    /// without its extension.</summary>
    public string Title => _title ??= ReadTitle();

    public AppleNote WithContent(string content) => new(Path, content);

    public string ReplacingBody(string body) => Header + body;

    public string? Property(string key)
    {
        if (Frontmatter.Entry(key) is not { Value: { } value } entry)
        {
            return null;
        }
        if (value.Kind != AppleValueKind.List)
        {
            return value.Display;
        }
        var raw = Content.Substring(entry.Start, entry.Length);
        var end = 0;
        while (end < raw.Length && !AppleText.IsNewline(raw[end])) end++;
        var first = raw[..end];
        var colon = first.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? null : AppleText.TrimWhitespace(first[(colon + 1)..]);
    }

    private string ReadTitle()
    {
        if (ExtractHeadingTitle(Body) is { } title)
        {
            return title;
        }
        var name = Path[(Path.LastIndexOf('/') + 1)..];
        return AppleText.DeletingPathExtension(name);
    }

    /// <summary>Port of <c>NoteDocument.extractHeadingTitle(from:)</c>: first top-level
    /// H1 heading outside fenced code blocks, supporting ATX (<c># </c>) and Setext
    /// (<c>===</c>) headings across CRLF and Unicode newlines.</summary>
    internal static string? ExtractHeadingTitle(string body)
    {
        var offset = 0;
        (char Marker, int Count)? fence = null;
        var paragraphLines = new List<string>();
        while (offset < body.Length)
        {
            var newline = offset;
            while (newline < body.Length && !AppleText.IsNewline(body[newline])) newline++;
            var line = body[offset..newline];
            var nextOffset = newline < body.Length ? newline + 1 : body.Length;
            if (newline < body.Length && body[newline] == '\r' && nextOffset < body.Length && body[nextOffset] == '\n')
            {
                nextOffset++;
            }

            if (fence is { } active)
            {
                if (IsClosingFence(line, active.Marker, active.Count)) fence = null;
                paragraphLines.Clear();
                offset = nextOffset;
                continue;
            }
            if (OpeningFence(line) is { } opened)
            {
                fence = opened;
                paragraphLines.Clear();
                offset = nextOffset;
                continue;
            }

            if (line.Length >= 2 && line[0] == '#' && line[1] == ' ' && AppleText.HasGraphemePrefix(line, "# "))
            {
                return AppleText.TrimWhitespace(line[2..]);
            }
            if (paragraphLines.Count > 0 && IsSetextH1Underline(line))
            {
                return string.Join(" ", paragraphLines.Select(AppleText.TrimWhitespace));
            }

            if (AppleText.TrimWhitespace(line).Length == 0 || IsBlockInterruptor(line))
            {
                paragraphLines.Clear();
            }
            else
            {
                paragraphLines.Add(line);
            }
            offset = nextOffset;
        }
        return null;
    }

    private static ReadOnlySpan<char> StripUpToThreeLeadingSpaces(string line, out bool valid)
    {
        var index = 0;
        while (index < line.Length && index < 3 && line[index] == ' ') index++;
        if (index >= line.Length || line[index] is ' ' or '\t')
        {
            valid = false;
            return default;
        }
        valid = true;
        return line.AsSpan(index);
    }

    private static (char Marker, int Count)? OpeningFence(string line)
    {
        var rest = StripUpToThreeLeadingSpaces(line, out var valid);
        if (!valid || rest[0] is not ('`' or '~')) return null;
        var marker = rest[0];
        var count = 0;
        while (count < rest.Length && rest[count] == marker) count++;
        if (count < 3) return null;
        if (marker == '`' && rest[count..].Contains('`')) return null;
        return (marker, count);
    }

    private static bool IsClosingFence(string line, char marker, int count)
    {
        var rest = StripUpToThreeLeadingSpaces(line, out var valid);
        if (!valid || rest[0] != marker) return false;
        var run = 0;
        while (run < rest.Length && rest[run] == marker) run++;
        if (run < count) return false;
        for (var i = run; i < rest.Length; i++)
        {
            if (rest[i] is not (' ' or '\t')) return false;
        }
        return true;
    }

    private static bool IsSetextH1Underline(string line)
    {
        var rest = StripUpToThreeLeadingSpaces(line, out var valid);
        if (!valid || rest[0] != '=') return false;
        var run = 0;
        while (run < rest.Length && rest[run] == '=') run++;
        if (run < 1) return false;
        for (var i = run; i < rest.Length; i++)
        {
            if (rest[i] is not (' ' or '\t')) return false;
        }
        return true;
    }

    private static bool IsBlockInterruptor(string line)
    {
        var rest = StripUpToThreeLeadingSpaces(line, out var valid);
        if (!valid) return true;
        var first = rest[0];
        if (first is '>' or '#') return true;
        if (first is '-' or '*' or '_')
        {
            var nonSpace = 0;
            var allSame = true;
            foreach (var c in rest)
            {
                if (c is ' ' or '\t') continue;
                nonSpace++;
                if (c != first) allSame = false;
            }
            if (nonSpace >= 3 && allSame) return true;
            if (first is '-' or '*' && rest.Length >= 2 && rest[1] is ' ' or '\t') return true;
        }
        if (first == '+' && rest.Length >= 2 && rest[1] is ' ' or '\t') return true;
        if (char.IsAsciiDigit(first))
        {
            var digits = 0;
            while (digits < rest.Length && char.IsAsciiDigit(rest[digits])) digits++;
            if (digits <= 9 && digits < rest.Length && rest[digits] is '.' or ')')
            {
                var after = digits + 1;
                if (after == rest.Length || rest[after] is ' ' or '\t') return true;
            }
        }
        return false;
    }
}

/// <summary>Port of <c>NoteReference</c> target parsing and matching
/// (native-ios/Sources/NoteReference.swift).</summary>
internal sealed record AppleReference(string Target, string Label, bool ExplicitLabel)
{
    private const string FragmentPrefix = "#zerus-note:";

    public static AppleReference? FromWikilink(string wikilink)
    {
        // Swift's contains("\n") compares characters: a CRLF pair is one
        // character, so only a bare LF disqualifies the link.
        if (!wikilink.StartsWith("[[", StringComparison.Ordinal) || !wikilink.EndsWith("]]", StringComparison.Ordinal) || wikilink.Length < 4)
        {
            return null;
        }
        for (var index = 0; index < wikilink.Length; index++)
        {
            if (wikilink[index] == '\n' && (index == 0 || wikilink[index - 1] != '\r'))
            {
                return null;
            }
        }
        var inner = wikilink[2..^2];
        var bar = inner.IndexOf('|', StringComparison.Ordinal);
        var target = AppleText.TrimWhitespace(bar < 0 ? inner : inner[..bar]);
        if (target.Length == 0)
        {
            return null;
        }
        return new AppleReference(target, bar >= 0 ? inner[(bar + 1)..] : target, bar >= 0);
    }

    /// <summary><c>init?(url:)</c> for a destination already normalized to a URL string.</summary>
    public static AppleReference? FromUrl(string value)
    {
        if (value.StartsWith(FragmentPrefix, StringComparison.Ordinal))
        {
            if (AppleText.PercentDecode(value[FragmentPrefix.Length..]) is { } decoded)
            {
                var bar = decoded.IndexOf('|', StringComparison.Ordinal);
                var target = bar < 0 ? decoded : decoded[..bar];
                return target.Length == 0 ? null : new AppleReference(target, bar >= 0 ? decoded[(bar + 1)..] : target, bar >= 0);
            }
            return null;
        }
        if (!value.StartsWith("zerus-note:", StringComparison.Ordinal))
        {
            return null;
        }
        var question = value.IndexOf('?', StringComparison.Ordinal);
        if (question < 0)
        {
            return null;
        }
        var hash = value.IndexOf('#', question);
        var query = hash < 0 ? value[(question + 1)..] : value[(question + 1)..hash];
        var items = query.Split('&').Select(item =>
        {
            var equals = item.IndexOf('=', StringComparison.Ordinal);
            return (Name: AppleText.PercentDecode(equals < 0 ? item : item[..equals]), Value: equals < 0 ? null : AppleText.PercentDecode(item[(equals + 1)..]));
        }).ToList();
        var found = items.FirstOrDefault(item => item.Name == "target").Value;
        if (string.IsNullOrEmpty(found))
        {
            return null;
        }
        var label = items.FirstOrDefault(item => item.Name == "label").Value ?? found;
        return new AppleReference(found, label, items.FirstOrDefault(item => item.Name == "alias").Value == "1");
    }

    /// <summary><c>fragmentDestination(label:)</c>.</summary>
    public string FragmentDestination(string label) =>
        FragmentPrefix + AppleText.PercentEncode(Target + "|" + label, AppleText.IsAlphanumeric);

    private List<AppleNote> ExactTargets(IEnumerable<AppleNote> candidates)
    {
        if (Target.StartsWith("zerus:", StringComparison.Ordinal))
        {
            var id = Target[6..];
            return candidates.Where(note => note.StableId == id).ToList();
        }
        var normalized = Target.ToLowerInvariant().Replace('\\', '/');
        var paths = candidates.Where(note => note.Path.Equals(normalized, StringComparison.OrdinalIgnoreCase)
            || AppleText.DeletingPathExtension(note.Path).Equals(normalized, StringComparison.OrdinalIgnoreCase)).ToList();
        return paths.Count > 0 ? paths : candidates.Where(note => AppleText.EqualsIgnoringCase(note.Title, Target)).ToList();
    }

    /// <summary><c>targets(in:includeHeadingFragments:)</c> without Trash
    /// (heading fragments included unless <paramref name="headingFragments"/> is false).</summary>
    public List<AppleNote> Targets(IReadOnlyList<AppleNote> notes, bool headingFragments = true)
    {
        var candidates = notes.Where(note => !note.Trashed).ToList();
        var direct = ExactTargets(candidates);
        if (direct.Count > 0 || !headingFragments)
        {
            return direct;
        }
        for (var index = Target.Length - 1; index > 0; index--)
        {
            if (Target[index] != '#')
            {
                continue;
            }
            var found = (this with { Target = Target[..index] }).ExactTargets(candidates);
            if (found.Count > 0)
            {
                return found;
            }
        }
        return [];
    }

    public string? Heading(AppleNote note)
    {
        if (ExactTargets([note]).Count > 0)
        {
            return null;
        }
        for (var index = Target.Length - 1; index > 0; index--)
        {
            if (Target[index] == '#' && (this with { Target = Target[..index] }).ExactTargets([note]).Count > 0)
            {
                return Target[(index + 1)..];
            }
        }
        return null;
    }
}
