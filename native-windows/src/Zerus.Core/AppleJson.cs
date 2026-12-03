using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>
/// The <c>JSONSerialization</c> object model the Apple apps edit
/// <c>.zerus/properties.json</c> and <c>.zerus/tasks.json</c> with: objects
/// are <see cref="Dictionary{TKey,TValue}"/> (unordered; written with sorted
/// keys), arrays <see cref="List{T}"/>, strings, booleans,
/// <see cref="AppleJsonNumber"/> and null.
/// <para>
/// <see cref="Write"/> reproduces <c>JSONSerialization.data(withJSONObject:)</c>
/// with <c>.sortedKeys</c> and <c>.withoutEscapingSlashes</c>, optionally
/// <c>.prettyPrinted</c>, and throws <see cref="AppleJsonUnsupportedException"/>
/// for anything whose exact Apple output is not certain: fractional numbers
/// whose Double (<c>%.17g</c>) and NSDecimalNumber spellings differ, invalid
/// Unicode, empty pretty-printed containers (unless opted in), and keys whose
/// collation order is not certain.
/// </para>
/// </summary>
internal static partial class AppleJson
{
    /// <summary>Parses a JSON document. Duplicate keys are refused because
    /// Foundation keeps only one of them.</summary>
    public static object? Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        return Convert(document.RootElement);
    }

    private static object? Convert(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ConvertObject(element),
        JsonValueKind.Array => element.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => new AppleJsonNumber(element.GetRawText()),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static Dictionary<string, object?> ConvertObject(JsonElement element)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!result.TryAdd(property.Name, Convert(property.Value)))
            {
                throw new JsonException("Duplicate key " + property.Name);
            }
        }
        return result;
    }

    public static object? Clone(object? value) => value switch
    {
        Dictionary<string, object?> map => map.ToDictionary(pair => pair.Key, pair => Clone(pair.Value), StringComparer.Ordinal),
        List<object?> list => list.Select(Clone).ToList(),
        _ => value,
    };

    /// <summary><c>NSDictionary.isEqual</c> for parsed values.</summary>
    public static bool Same(object? left, object? right) => (left, right) switch
    {
        (null, null) => true,
        (Dictionary<string, object?> a, Dictionary<string, object?> b) => a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && Same(pair.Value, other)),
        (List<object?> a, List<object?> b) => a.Count == b.Count && a.Zip(b).All(pair => Same(pair.First, pair.Second)),
        (string a, string b) => a == b,
        (bool a, bool b) => a == b,
        (AppleJsonNumber a, AppleJsonNumber b) => a.Raw == b.Raw,
        _ => false,
    };

    /// <summary>Swift <c>as? [[String: Any]]</c>.</summary>
    public static List<Dictionary<string, object?>>? Objects(object? value) =>
        value is List<object?> list && list.All(item => item is Dictionary<string, object?>)
            ? list.Cast<Dictionary<string, object?>>().ToList()
            : null;

    public static string Write(object? value, bool pretty) => Write(value, pretty, emptyContainers: false, fractions: false);

    /// <summary>
    /// <see cref="Write(object?, bool)"/> with opt-in extensions.
    /// <paramref name="emptyContainers"/>: Foundation pretty-prints an empty
    /// array or object as the opening bracket, two newlines, the closing
    /// indent and the closing bracket (<c>"[\n\n  ]"</c>), as Mac-written
    /// <c>.zerus/views.json</c> and <c>.zerus/saved-views.json</c> show.
    /// <paramref name="fractions"/> writes non-integer numbers as parsed, for
    /// device-local files no Apple app reads.
    /// </summary>
    public static string Write(object? value, bool pretty, bool emptyContainers, bool fractions)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value, new Style(pretty, emptyContainers, fractions), 0);
        return builder.ToString();
    }

    private readonly record struct Style(bool Pretty, bool EmptyContainers, bool Fractions);

    private static void WriteValue(StringBuilder builder, object? value, Style style, int depth)
    {
        var pretty = style.Pretty;
        switch (value)
        {
            case null:
                builder.Append("null");
                break;
            case bool flag:
                builder.Append(flag ? "true" : "false");
                break;
            case string text:
                WriteString(builder, text);
                break;
            case AppleJsonNumber number:
                if (style.Fractions && double.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction) && double.IsFinite(fraction))
                {
                    builder.Append(number.Raw);
                    break;
                }
                if (IntegerPattern().IsMatch(number.Raw) && number.Raw != "-0" && long.TryParse(number.Raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                {
                    builder.Append(number.Raw);
                    break;
                }
                builder.Append(Fraction(number.Raw) ?? throw new AppleJsonUnsupportedException($"the number {number.Raw}"));
                break;
            case List<object?> list:
                if (list.Count == 0)
                {
                    if (pretty && style.EmptyContainers)
                    {
                        builder.Append("[\n");
                        NewLine(builder, pretty, depth);
                        builder.Append(']');
                        break;
                    }
                    if (pretty)
                    {
                        throw new AppleJsonUnsupportedException("an empty list");
                    }
                    builder.Append("[]");
                    break;
                }
                builder.Append('[');
                for (var index = 0; index < list.Count; index++)
                {
                    if (index > 0) builder.Append(',');
                    NewLine(builder, pretty, depth + 1);
                    WriteValue(builder, list[index], style, depth + 1);
                }
                NewLine(builder, pretty, depth);
                builder.Append(']');
                break;
            case Dictionary<string, object?> map:
                if (map.Count == 0)
                {
                    if (pretty && style.EmptyContainers)
                    {
                        builder.Append("{\n");
                        NewLine(builder, pretty, depth);
                        builder.Append('}');
                        break;
                    }
                    if (pretty)
                    {
                        throw new AppleJsonUnsupportedException("an empty object");
                    }
                    builder.Append("{}");
                    break;
                }
                builder.Append('{');
                var first = true;
                foreach (var key in SortedKeys(map.Keys))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    NewLine(builder, pretty, depth + 1);
                    WriteString(builder, key);
                    builder.Append(pretty ? " : " : ":");
                    WriteValue(builder, map[key], style, depth + 1);
                }
                NewLine(builder, pretty, depth);
                builder.Append('}');
                break;
            default:
                throw new AppleJsonUnsupportedException("an unexpected value");
        }
    }

    private static void NewLine(StringBuilder builder, bool pretty, int depth)
    {
        if (pretty)
        {
            builder.Append('\n').Append(' ', depth * 2);
        }
    }

    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (char.IsSurrogate(c) && !(char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])))
            {
                throw new AppleJsonUnsupportedException("text that is not valid Unicode");
            }
            if (char.IsHighSurrogate(c))
            {
                builder.Append(c).Append(text[++index]);
                continue;
            }
            builder.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\b' => "\\b",
                '\f' => "\\f",
                // JSONWriter.serializeString: other C0 controls as \u00xx
                // (lowercase hex); DEL and everything above are written as is.
                < ' ' => "\\u00" + ((int)c).ToString("x2", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }
        builder.Append('"');
    }

    /// <summary>
    /// <c>.sortedKeys</c> orders keys with <c>compare(_:options: [.numeric,
    /// .caseInsensitive, .forcedOrdering], range:, locale: NSLocale.system)</c>:
    /// the ICU root collation at secondary strength (case ignored, accents
    /// kept) with numeric ordering. With ICU available (Windows 10 1903+),
    /// keys are sorted by the same collation; keys that compare equal there
    /// (only forced ordering separates them) and characters whose collation
    /// may depend on the Unicode version (unassigned, private-use, format,
    /// control and supplementary-plane characters) are refused.
    /// Without ICU, only printable ASCII keys whose order is certain are sorted.
    /// </summary>
    internal static List<string> SortedKeys(IEnumerable<string> keys)
    {
        var sorted = keys.ToList();
        if (IcuAvailable && sorted.All(StableCollation))
        {
            var tied = false;
            sorted.Sort((left, right) =>
            {
                var order = Root.Compare(left, right, RootOptions);
                tied |= order == 0 && !string.Equals(left, right, StringComparison.Ordinal);
                return order != 0 ? order : string.CompareOrdinal(left, right);
            });
            if (tied)
            {
                throw new AppleJsonUnsupportedException("names whose sort order on Apple devices isn’t certain");
            }
            return sorted;
        }
        var uncertain = false;
        sorted.Sort((left, right) =>
        {
            var icu = CompareKeys(left, right, IcuRank);
            if (icu == 0 || Math.Sign(icu) != Math.Sign(CompareKeys(left, right, c => char.ToLowerInvariant(c)))
                || Math.Sign(icu) != Math.Sign(CompareKeys(left, right, c => char.ToUpperInvariant(c))))
            {
                uncertain |= left != right;
            }
            return icu != 0 ? icu : string.CompareOrdinal(left, right);
        });
        if (uncertain)
        {
            throw new AppleJsonUnsupportedException("names whose sort order on Apple devices isn’t certain");
        }
        return sorted;
    }

    private static readonly CompareInfo Root = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions RootOptions = CompareOptions.IgnoreCase | CompareOptions.NumericOrdering;

    /// <summary>The ICU root collation is in use (not NLS or invariant
    /// globalization): it puts <c>_</c> before <c>-</c>, keeps accents and
    /// compares digit runs numerically.</summary>
    internal static readonly bool IcuAvailable = Probe();

    private static bool Probe()
    {
        try
        {
            return Root.Compare("a_b", "a-b", RootOptions) < 0 && Root.Compare("Acao", "Ação", RootOptions) < 0
                && Root.Compare("Item 2", "Item 10", RootOptions) < 0 && Root.Compare("work", "Work", RootOptions) == 0
                && Root.Compare("a b", "ab", RootOptions) < 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool StableCollation(string key)
    {
        foreach (var c in key)
        {
            if (char.IsSurrogate(c)) return false;
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.OtherNotAssigned:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.Format:
                case UnicodeCategory.Control:
                case UnicodeCategory.Surrogate:
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// A fractional number as both Foundation readers would write it back:
    /// a Double prints with <c>%.17g</c> (Mac-written
    /// <c>native-bulk-history.json</c> dates show 17 significant digits),
    /// an NSDecimalNumber prints its plain decimal digits. The number is
    /// written only when both spellings agree (so whichever type the Apple
    /// reader produced, the bytes match); otherwise null.
    /// </summary>
    internal static string? Fraction(string raw)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || DecimalText(raw) is not { } plain)
        {
            return null;
        }
        var printed = PrintfG17(value);
        return printed == plain ? printed : null;
    }

    /// <summary>C <c>printf("%.17g")</c>.</summary>
    internal static string PrintfG17(double value)
    {
        if (value == 0) return double.IsNegative(value) ? "-0" : "0";
        // "E16": one digit, a point, 16 digits and the exponent, correctly rounded.
        var scientific = value.ToString("E16", CultureInfo.InvariantCulture);
        var negative = scientific[0] == '-';
        if (negative) scientific = scientific[1..];
        var mark = scientific.IndexOf('E', StringComparison.Ordinal);
        var digits = scientific[..mark].Replace(".", string.Empty, StringComparison.Ordinal);
        var exponent = int.Parse(scientific[(mark + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string body;
        if (exponent < -4 || exponent >= 17)
        {
            var fraction = digits[1..].TrimEnd('0');
            body = digits[0] + (fraction.Length > 0 ? "." + fraction : string.Empty)
                + "e" + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
        }
        else if (exponent < 0)
        {
            body = ("0." + new string('0', -exponent - 1) + digits).TrimEnd('0');
        }
        else
        {
            var whole = digits[..(exponent + 1)];
            var fraction = digits[(exponent + 1)..].TrimEnd('0');
            body = whole + (fraction.Length > 0 ? "." + fraction : string.Empty);
        }
        return (negative ? "-" : string.Empty) + body;
    }

    /// <summary>NSDecimalNumber's description of a JSON number: its exact
    /// digits in plain notation without trailing zeros, or null beyond
    /// NSDecimal's 38 significant digits.</summary>
    internal static string? DecimalText(string raw)
    {
        var match = JsonNumberPattern().Match(raw);
        if (!match.Success) return null;
        var negative = match.Groups[1].Success;
        var digits = match.Groups[2].Value + match.Groups[3].Value;
        var exponent = match.Groups[2].Value.Length;
        if (match.Groups[4].Success)
        {
            if (!int.TryParse(match.Groups[4].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var shift) || Math.Abs(shift) > 400) return null;
            exponent += shift;
        }
        var leading = digits.Length - digits.TrimStart('0').Length;
        digits = digits.TrimStart('0');
        exponent -= leading;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) return "0";
        if (digits.Length > 38 || exponent > 160 || exponent < -160) return null;
        string body;
        if (exponent <= 0) body = "0." + new string('0', -exponent) + digits;
        else if (exponent >= digits.Length) body = digits + new string('0', exponent - digits.Length);
        else body = digits[..exponent] + "." + digits[exponent..];
        return (negative ? "-" : string.Empty) + body;
    }

    [GeneratedRegex(@"^(-)?([0-9]+)(?:\.([0-9]+))?(?:[eE]([-+]?[0-9]+))?$")]
    private static partial Regex JsonNumberPattern();

    // CLDR root collation order of printable ASCII (letters case-folded).
    private const string IcuOrder = " _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$0123456789abcdefghijklmnopqrstuvwxyz";

    private static int IcuRank(char c)
    {
        var index = IcuOrder.IndexOf(char.ToLowerInvariant(c), StringComparison.Ordinal);
        return index < 0 ? -1 : index;
    }

    /// <summary>Numeric, case-insensitive comparison by <paramref name="rank"/>;
    /// 0 when equal under those rules or when the deciding characters fall
    /// outside printable ASCII (the caller then refuses).</summary>
    private static int CompareKeys(string left, string right, Func<char, int> rank)
    {
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsAsciiDigit(left[i]) && char.IsAsciiDigit(right[j]))
            {
                var a = Digits(left, ref i);
                var b = Digits(right, ref j);
                var (x, y) = (a.TrimStart('0'), b.TrimStart('0'));
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                var order = string.CompareOrdinal(x, y);
                if (order != 0) return order;
                if (a != b) return 0;
                continue;
            }
            var (l, r) = (left[i], right[j]);
            if (l != r)
            {
                if (l is < ' ' or > '~' || r is < ' ' or > '~') return 0;
                var (p, q) = (rank(l), rank(r));
                if (p < 0 || q < 0) return 0;
                if (p != q) return p.CompareTo(q);
            }
            i++;
            j++;
        }
        return (left.Length - i).CompareTo(right.Length - j);
    }

    private static string Digits(string text, ref int index)
    {
        var start = index;
        while (index < text.Length && char.IsAsciiDigit(text[index])) index++;
        return text[start..index];
    }

    [GeneratedRegex("^-?(0|[1-9][0-9]*)$")]
    private static partial Regex IntegerPattern();
}

internal sealed record AppleJsonNumber(string Raw);

internal sealed class AppleJsonUnsupportedException(string reason) : Exception(reason);
