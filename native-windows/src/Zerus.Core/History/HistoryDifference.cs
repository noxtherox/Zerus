using System.Globalization;

namespace Zerus.Core.History;

/// <summary>Port of <c>MacHistoryDifference</c>
/// (native-macos/Sources/MacHistoryDifference.swift): a line comparison that
/// keeps common prefix/suffix lines and bounds the quadratic table to the
/// changed section.</summary>
public static class HistoryDifference
{
    public static HistoryDifferenceReport Compare(string before, string after, CancellationToken cancellation = default)
    {
        var left = before.Length == 0 ? [] : before.Split('\n');
        var right = after.Length == 0 ? [] : after.Split('\n');
        int prefix = 0, suffix = 0;
        while (prefix < Math.Min(left.Length, right.Length) && left[prefix] == right[prefix])
        {
            cancellation.ThrowIfCancellationRequested();
            prefix++;
        }
        while (suffix < Math.Min(left.Length, right.Length) - prefix && left[left.Length - suffix - 1] == right[right.Length - suffix - 1])
        {
            cancellation.ThrowIfCancellationRequested();
            suffix++;
        }
        int n = left.Length - prefix - suffix, m = right.Length - prefix - suffix;
        var result = new List<HistoryDifferenceLine>();
        int i = 0, j = 0;
        void Append(HistoryDifferenceKind kind)
        {
            var text = kind == HistoryDifferenceKind.Added ? right[j] : left[i];
            result.Add(new HistoryDifferenceLine(result.Count, kind, text,
                kind == HistoryDifferenceKind.Added ? null : i + 1,
                kind == HistoryDifferenceKind.Removed ? null : j + 1));
            if (kind != HistoryDifferenceKind.Added) i++;
            if (kind != HistoryDifferenceKind.Removed) j++;
        }
        for (var index = 0; index < prefix; index++) Append(HistoryDifferenceKind.Same);
        var coarse = n > 0 && m > 120_000 / n;
        if (n == 0 || m == 0 || coarse)
        {
            for (var index = 0; index < n; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                Append(HistoryDifferenceKind.Removed);
            }
            for (var index = 0; index < m; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                Append(HistoryDifferenceKind.Added);
            }
        }
        else
        {
            var width = m + 1;
            var table = new int[(n + 1) * width];
            for (var a = n - 1; a >= 0; a--)
            {
                cancellation.ThrowIfCancellationRequested();
                for (var b = m - 1; b >= 0; b--)
                {
                    table[a * width + b] = left[prefix + a] == right[prefix + b]
                        ? table[(a + 1) * width + b + 1] + 1
                        : Math.Max(table[(a + 1) * width + b], table[a * width + b + 1]);
                }
            }
            int x = 0, y = 0;
            while (x < n || y < m)
            {
                cancellation.ThrowIfCancellationRequested();
                if (x < n && y < m && left[i] == right[j])
                {
                    Append(HistoryDifferenceKind.Same);
                    x++;
                    y++;
                }
                else if (y < m && (x == n || table[x * width + y + 1] >= table[(x + 1) * width + y]))
                {
                    Append(HistoryDifferenceKind.Added);
                    y++;
                }
                else
                {
                    Append(HistoryDifferenceKind.Removed);
                    x++;
                }
            }
        }
        for (var index = 0; index < suffix; index++) Append(HistoryDifferenceKind.Same);
        return new HistoryDifferenceReport(result, coarse);
    }

    /// <summary>The changed middle of a line compared with its counterpart,
    /// by user-perceived characters (grapheme clusters).</summary>
    public static HistoryHighlight Highlight(string text, string other)
    {
        var a = Elements(text);
        var b = Elements(other);
        int start = 0;
        while (start < a.Count && start < b.Count && a[start] == b[start]) start++;
        int end = a.Count, otherEnd = b.Count;
        while (end > start && otherEnd > start && a[end - 1] == b[otherEnd - 1])
        {
            end--;
            otherEnd--;
        }
        return new HistoryHighlight(string.Concat(a.Take(start)), string.Concat(a.Skip(start).Take(end - start)), string.Concat(a.Skip(end)));
    }

    /// <summary>The changed line a row's in-line highlight compares with
    /// (MacHistoryDifferenceView row): the next line when it is changed the
    /// other way, else the previous one; null for unchanged lines.</summary>
    public static HistoryDifferenceLine? Counterpart(HistoryDifferenceReport report, int index)
    {
        ArgumentNullException.ThrowIfNull(report);
        var lines = report.Lines;
        if (index < 0 || index >= lines.Count || lines[index].Kind == HistoryDifferenceKind.Same) return null;
        var kind = lines[index].Kind;
        if (index + 1 < lines.Count && lines[index + 1].Kind != HistoryDifferenceKind.Same && lines[index + 1].Kind != kind) return lines[index + 1];
        if (index > 0 && lines[index - 1].Kind != HistoryDifferenceKind.Same && lines[index - 1].Kind != kind) return lines[index - 1];
        return null;
    }

    /// <summary>The in-line highlight of a changed row, or null.</summary>
    public static HistoryHighlight? RowHighlight(HistoryDifferenceReport report, int index) =>
        Counterpart(report, index) is { } other ? Highlight(report.Lines[index].Text, other.Text) : null;

    private static List<string> Elements(string text)
    {
        var result = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) result.Add(enumerator.GetTextElement());
        return result;
    }
}
