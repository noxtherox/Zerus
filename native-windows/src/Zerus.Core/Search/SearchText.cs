using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Zerus.Core.Search;

/// <summary>A highlighted span of displayed text, in UTF-16 code units.</summary>
public readonly record struct TextRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Text rules of <c>NativeSearch</c> (native-ios/Sources/NativeSearch.swift):
/// diacritic- and case-insensitive folding, alphanumeric word splitting, the
/// one-edit typo rule and case/diacritic-insensitive matching for excerpts and
/// highlights.
/// </summary>
public static class SearchText
{
    private static readonly ConcurrentDictionary<int, string> FoldCache = new();

    /// <summary><c>NativeSearch.normalize</c>: Foundation
    /// <c>folding([.diacriticInsensitive, .caseInsensitive])</c>. Each scalar is
    /// decomposed, stripped of nonspacing marks, recomposed and lowercased;
    /// the case-folding expansions Foundation applies to ß/ẞ and final sigma
    /// are reproduced.</summary>
    public static string Fold(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var ascii = true;
        foreach (var c in value)
        {
            if (c >= 0x80)
            {
                ascii = false;
                break;
            }
        }
        if (ascii)
        {
            return value.ToLowerInvariant();
        }
        var builder = new StringBuilder(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            var length = RuneLength(value, index);
            builder.Append(FoldRune(value, index, length));
            index += length;
        }
        return builder.ToString();
    }

    /// <summary>The folded text plus, for each folded character, the
    /// original range it came from, so matches map back onto the original.</summary>
    internal static string FoldMapped(string value, out int[] starts, out int[] ends)
    {
        var builder = new StringBuilder(value.Length);
        var startList = new List<int>(value.Length);
        var endList = new List<int>(value.Length);
        var index = 0;
        while (index < value.Length)
        {
            var length = RuneLength(value, index);
            var folded = value[index] < 0x80 ? null : FoldRune(value, index, length);
            if (folded is null)
            {
                builder.Append(char.ToLowerInvariant(value[index]));
                startList.Add(index);
                endList.Add(index + 1);
            }
            else
            {
                foreach (var c in folded)
                {
                    builder.Append(c);
                    startList.Add(index);
                    endList.Add(index + length);
                }
            }
            index += length;
        }
        starts = [.. startList];
        ends = [.. endList];
        return builder.ToString();
    }

    private static int RuneLength(string value, int index) =>
        char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]) ? 2 : 1;

    private static string FoldRune(string value, int index, int length)
    {
        var c = value[index];
        if (c < 0x80)
        {
            return char.ToLowerInvariant(c).ToString();
        }
        var key = length == 2 ? char.ConvertToUtf32(c, value[index + 1]) : c;
        return FoldCache.GetOrAdd(key, static scalar =>
        {
            if (scalar is 0xDF or 0x1E9E) return "ss";
            if (scalar is 0x3C2 or 0x3A3) return "σ";
            string text;
            try
            {
                text = char.ConvertFromUtf32(scalar);
            }
            catch (ArgumentOutOfRangeException)
            {
                return ((char)scalar).ToString();
            }
            string decomposed;
            try
            {
                decomposed = text.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                return text;
            }
            var stripped = new StringBuilder(decomposed.Length);
            foreach (var part in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                {
                    stripped.Append(part);
                }
            }
            return stripped.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        });
    }

    /// <summary><c>NativeSearch.words</c>: runs of Unicode letters, marks and
    /// numbers (<c>CharacterSet.alphanumerics</c>).</summary>
    public static List<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<string>();
        var start = -1;
        var index = 0;
        while (index < text.Length)
        {
            var length = RuneLength(text, index);
            bool alphanumeric;
            if (text[index] < 0x80)
            {
                alphanumeric = char.IsAsciiLetterOrDigit(text[index]);
            }
            else
            {
                alphanumeric = Rune.TryGetRuneAt(text, index, out var rune) && AppleText.IsAlphanumeric(rune);
            }
            if (alphanumeric)
            {
                if (start < 0) start = index;
            }
            else if (start >= 0)
            {
                words.Add(text[start..index]);
                start = -1;
            }
            index += length;
        }
        if (start >= 0)
        {
            words.Add(text[start..]);
        }
        return words;
    }

    /// <summary>Distinct words in first-seen order (matching only asks whether
    /// any word qualifies, so duplicates add nothing).</summary>
    internal static string[] DistinctWords(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<string>();
        foreach (var word in Words(text))
        {
            if (seen.Add(word)) output.Add(word);
        }
        return [.. output];
    }

    /// <summary><c>NativeSearch.near</c>: equal, or one substitution, adjacent
    /// transposition, insertion or deletion away, for tokens of four or more
    /// characters.</summary>
    public static bool Near(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (string.Equals(left, right, StringComparison.Ordinal)) return true;
        var a = left.AsSpan();
        var b = right.AsSpan();
        if (a.Length < 4 || Math.Abs(a.Length - b.Length) > 1) return false;
        var i = 0;
        while (i < Math.Min(a.Length, b.Length) && a[i] == b[i]) i++;
        if (a.Length == b.Length)
        {
            if (Tail(a, i + 1).SequenceEqual(Tail(b, i + 1))) return true;
            return i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && Tail(a, i + 2).SequenceEqual(Tail(b, i + 2));
        }
        return a.Length > b.Length
            ? Tail(a, i + 1).SequenceEqual(Tail(b, i))
            : Tail(a, i).SequenceEqual(Tail(b, i + 1));

        static ReadOnlySpan<char> Tail(ReadOnlySpan<char> span, int start) => start >= span.Length ? [] : span[start..];
    }

    /// <summary>Swift <c>split(whereSeparator: \.isWhitespace)</c>.</summary>
    public static string[] Tokens(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tokens = new List<string>();
        var start = -1;
        for (var index = 0; index < query.Length; index++)
        {
            if (char.IsWhiteSpace(query[index]))
            {
                if (start >= 0)
                {
                    tokens.Add(query[start..index]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = index;
            }
        }
        if (start >= 0) tokens.Add(query[start..]);
        return [.. tokens];
    }

    /// <summary>Whitespace-separated words joined by single spaces.</summary>
    internal static string Collapse(string text) => string.Join(' ', Tokens(text));

    /// <summary>A case- and diacritic-insensitive matcher over one text
    /// (<c>range(of:options: [.caseInsensitive, .diacriticInsensitive])</c>).</summary>
    internal sealed class Matcher
    {
        private readonly string _text;
        private readonly string _folded;
        private readonly int[] _starts;
        private readonly int[] _ends;

        public Matcher(string text)
        {
            _text = text;
            _folded = FoldMapped(text, out _starts, out _ends);
        }

        /// <summary>The first match of <paramref name="token"/> starting at or
        /// after original offset <paramref name="from"/>.</summary>
        public TextRange? Find(string token, int from = 0)
        {
            var folded = Fold(token);
            if (folded.Length == 0) return null;
            var foldedFrom = Array.BinarySearch(_starts, from);
            if (foldedFrom < 0) foldedFrom = ~foldedFrom;
            else while (foldedFrom > 0 && _starts[foldedFrom - 1] == from) foldedFrom--;
            if (foldedFrom >= _folded.Length) return null;
            var at = _folded.IndexOf(folded, foldedFrom, StringComparison.Ordinal);
            if (at < 0) return null;
            var start = _starts[at];
            var end = _ends[at + folded.Length - 1];
            // A decomposed accent after the match belongs to its last letter.
            while (end < _text.Length && CharUnicodeInfo.GetUnicodeCategory(_text[end]) == UnicodeCategory.NonSpacingMark) end++;
            return new TextRange(start, end - start);
        }
    }

    /// <summary><c>MacSearchHighlight.apply</c>: every non-overlapping match
    /// of each whitespace-separated query token, merged into sorted,
    /// disjoint ranges.</summary>
    public static IReadOnlyList<TextRange> Highlights(string text, string query)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        var tokens = Tokens(query);
        if (tokens.Length == 0 || text.Length == 0) return [];
        var matcher = new Matcher(text);
        var ranges = new List<TextRange>();
        foreach (var token in tokens)
        {
            var from = 0;
            while (from < text.Length && matcher.Find(token, from) is { } range)
            {
                ranges.Add(range);
                from = Math.Max(range.End, from + 1);
            }
        }
        if (ranges.Count < 2) return ranges;
        ranges.Sort((x, y) => x.Start != y.Start ? x.Start.CompareTo(y.Start) : y.Length.CompareTo(x.Length));
        var merged = new List<TextRange> { ranges[0] };
        for (var index = 1; index < ranges.Count; index++)
        {
            var last = merged[^1];
            var next = ranges[index];
            if (next.Start <= last.End)
            {
                merged[^1] = new TextRange(last.Start, Math.Max(last.End, next.End) - last.Start);
            }
            else
            {
                merged.Add(next);
            }
        }
        return merged;
    }
}
