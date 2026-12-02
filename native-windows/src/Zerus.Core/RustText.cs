using System.Globalization;
using System.Text;

namespace Zerus.Core;

/// <summary>
/// String helpers that reproduce the Rust standard-library semantics used by
/// <c>zerus-core</c>, so the C# port reads and writes vault files identically.
/// All structural characters handled here are ASCII, so UTF-16 indices are
/// safe wherever the Rust code used UTF-8 byte offsets.
/// </summary>
internal static class RustText
{
    /// <summary>Rust <c>str::lines</c>: splits on <c>\n</c>, strips one
    /// <c>\r</c> only when it precedes <c>\n</c>, and emits no empty final line.</summary>
    public static List<string> Lines(string value)
    {
        var lines = new List<string>();
        foreach (var segment in SplitInclusive(value, '\n'))
        {
            if (!segment.EndsWith('\n'))
            {
                lines.Add(segment);
                continue;
            }
            var line = segment[..^1];
            lines.Add(line.EndsWith('\r') ? line[..^1] : line);
        }
        return lines;
    }

    /// <summary>Rust <c>str::split_inclusive</c>.</summary>
    public static IEnumerable<string> SplitInclusive(string value, char separator)
    {
        var start = 0;
        while (start < value.Length)
        {
            var index = value.IndexOf(separator, start);
            if (index < 0)
            {
                yield return value[start..];
                yield break;
            }
            yield return value[start..(index + 1)];
            start = index + 1;
        }
    }

    /// <summary>Rust <c>str::split_once</c>.</summary>
    public static bool SplitOnce(string value, char separator, out string before, out string after)
    {
        var index = value.IndexOf(separator);
        if (index < 0)
        {
            before = value;
            after = string.Empty;
            return false;
        }
        before = value[..index];
        after = value[(index + 1)..];
        return true;
    }

    public static bool StartsWithWhitespace(string value) => value.Length > 0 && char.IsWhiteSpace(value[0]);

    /// <summary>Rust <c>str::to_ascii_lowercase</c>: non-ASCII characters are unchanged.</summary>
    public static string AsciiLower(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(character is >= 'A' and <= 'Z' ? (char)(character + 32) : character);
        }
        return builder.ToString();
    }

    public static string AsciiUpper(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(character is >= 'a' and <= 'z' ? (char)(character - 32) : character);
        }
        return builder.ToString();
    }

    public static bool EqualsIgnoreAsciiCase(string left, string right) =>
        left.Length == right.Length && AsciiLower(left) == AsciiLower(right);

    /// <summary>Rust <c>str::parse::&lt;f64&gt;</c>, which is stricter than
    /// <see cref="double.TryParse(string?, out double)"/>: no whitespace, no
    /// group separators, ASCII digits only.</summary>
    public static bool TryParseRustFloat(string value, out double number)
    {
        number = 0;
        if (value.Length == 0)
        {
            return false;
        }
        var body = value;
        var negative = false;
        if (body[0] is '+' or '-')
        {
            negative = body[0] == '-';
            body = body[1..];
        }
        var lower = AsciiLower(body);
        if (lower is "inf" or "infinity")
        {
            number = negative ? double.NegativeInfinity : double.PositiveInfinity;
            return true;
        }
        if (lower == "nan")
        {
            number = double.NaN;
            return true;
        }

        var index = 0;
        var integerDigits = CountDigits(body, ref index);
        var fractionDigits = 0;
        if (index < body.Length && body[index] == '.')
        {
            index++;
            fractionDigits = CountDigits(body, ref index);
        }
        if (integerDigits == 0 && fractionDigits == 0)
        {
            return false;
        }
        if (index < body.Length && body[index] is 'e' or 'E')
        {
            index++;
            if (index < body.Length && body[index] is '+' or '-')
            {
                index++;
            }
            if (CountDigits(body, ref index) == 0)
            {
                return false;
            }
        }
        if (index != body.Length)
        {
            return false;
        }
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static int CountDigits(string value, ref int index)
    {
        var start = index;
        while (index < value.Length && value[index] is >= '0' and <= '9')
        {
            index++;
        }
        return index - start;
    }
}

/// <summary>Orders strings like Rust <c>String</c>/<c>BTreeMap</c>: by Unicode
/// scalar value (equivalent to UTF-8 byte order), not by UTF-16 code unit.</summary>
public sealed class ScalarOrdinalComparer : IComparer<string?>
{
    public static readonly ScalarOrdinalComparer Instance = new();

    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        var leftRunes = left.EnumerateRunes();
        var rightRunes = right.EnumerateRunes();
        while (true)
        {
            var hasLeft = leftRunes.MoveNext();
            var hasRight = rightRunes.MoveNext();
            if (!hasLeft || !hasRight)
            {
                return hasLeft.CompareTo(hasRight);
            }
            var compared = leftRunes.Current.Value.CompareTo(rightRunes.Current.Value);
            if (compared != 0)
            {
                return compared;
            }
        }
    }
}
