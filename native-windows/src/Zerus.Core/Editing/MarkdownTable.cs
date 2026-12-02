using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

public enum TableAlignment
{
    Automatic,
    Left,
    Center,
    Right,
}

/// <summary>
/// A GFM pipe table (port of <c>MarkdownTable.swift</c>): cells, column
/// alignments and the editing operations of the Mac table editor. An
/// unedited table keeps its original bytes; an edited one is written as
/// <c>| a | b |</c> rows with the original line ending.
/// </summary>
public sealed partial class MarkdownTable
{
    private readonly string? _original;
    private readonly List<List<string>> _originalRows;
    private readonly List<TableAlignment> _originalAlignments;

    public MarkdownTable(IEnumerable<IEnumerable<string>> rows, IEnumerable<TableAlignment>? alignments = null, string newline = "\n", string? original = null)
    {
        var list = rows.Select(row => row.ToList()).ToList();
        if (list.Count == 0) list.Add([string.Empty]);
        var columns = Math.Max(1, list[0].Count);
        Rows = list.Select(row => row.Concat(Enumerable.Repeat(string.Empty, Math.Max(0, columns - row.Count))).ToList()).ToList();
        var given = alignments?.ToList() ?? [];
        Alignments = Enumerable.Range(0, columns).Select(index => index < given.Count ? given[index] : TableAlignment.Automatic).ToList();
        Newline = newline;
        _original = original;
        _originalRows = Rows.Select(row => row.ToList()).ToList();
        _originalAlignments = [.. Alignments];
    }

    public List<List<string>> Rows { get; }
    public List<TableAlignment> Alignments { get; }
    public string Newline { get; }
    public int Columns => Rows[0].Count;

    /// <summary>The table's Markdown; the original bytes when nothing changed.</summary>
    public string Markdown
    {
        get
        {
            if (_original is not null && Alignments.SequenceEqual(_originalAlignments)
                && Rows.Count == _originalRows.Count && Rows.Zip(_originalRows).All(pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal)))
            {
                return _original;
            }
            static string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells.Select(EscapePipes)) + " |";
            return string.Join(Newline, new[] { Row(Rows[0]), Row(Alignments.Select(Delimiter)) }.Concat(Rows.Skip(1).Select(Row)));
        }
    }

    private static string Delimiter(TableAlignment alignment) => alignment switch
    {
        TableAlignment.Left => ":---",
        TableAlignment.Center => ":---:",
        TableAlignment.Right => "---:",
        _ => "---",
    };

    public static MarkdownTable Empty() => new([["Column 1", "Column 2"], [string.Empty, string.Empty]]);

    public void InsertRow(int index) => Rows.Insert(Math.Clamp(index, 0, Rows.Count), Enumerable.Repeat(string.Empty, Columns).ToList());

    public void RemoveRow(int index)
    {
        if (Rows.Count <= 1 || index < 0 || index >= Rows.Count) return;
        Rows.RemoveAt(index);
        // Promoting a body row keeps any extra cells it had.
        if (Columns > Alignments.Count)
        {
            var extra = Columns - Alignments.Count;
            Alignments.AddRange(Enumerable.Repeat(TableAlignment.Automatic, extra));
            foreach (var row in Rows) row.AddRange(Enumerable.Repeat(string.Empty, Math.Max(0, Columns - row.Count)));
        }
    }

    public void InsertColumn(int index)
    {
        index = Math.Clamp(index, 0, Columns);
        foreach (var row in Rows) row.Insert(index, string.Empty);
        Alignments.Insert(index, TableAlignment.Automatic);
    }

    public void RemoveColumn(int index)
    {
        if (Columns <= 1 || index < 0 || index >= Columns) return;
        foreach (var row in Rows) row.RemoveAt(index);
        Alignments.RemoveAt(index);
    }

    /// <summary>Parses a table block's source (header, delimiter, rows).
    /// Returns null when it isn't a GFM table.</summary>
    public static MarkdownTable? Parse(string source)
    {
        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count < 2) return null;
        var header = SplitRow(lines[0]);
        var delimiter = SplitRow(lines[1]);
        if (header.Count == 0 || header.Count != delimiter.Count || !delimiter.All(cell => DelimiterCell().IsMatch(cell))) return null;
        var alignments = delimiter.Select(cell => cell.StartsWith(':') ? (cell.EndsWith(':') ? TableAlignment.Center : TableAlignment.Left) : cell.EndsWith(':') ? TableAlignment.Right : TableAlignment.Automatic);
        var rows = new List<List<string>> { header };
        rows.AddRange(lines.Skip(2).Select(SplitRow));
        return new MarkdownTable(rows, alignments, newline, source.TrimEnd('\r', '\n'));
    }

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex DelimiterCell();

    /// <summary>MarkdownTable.splitRow: cells between unescaped pipes; an
    /// escaped pipe becomes a literal pipe in the cell.</summary>
    public static List<string> SplitRow(string line)
    {
        line = line.Trim(' ', '\t');
        var cells = new List<string>();
        var cell = new StringBuilder();
        var slashes = 0;
        var endedWithPipe = false;
        foreach (var c in line)
        {
            if (c == '|' && slashes % 2 == 0)
            {
                cells.Add(cell.ToString());
                cell.Clear();
                endedWithPipe = true;
            }
            else
            {
                if (c == '|') cell.Length--;
                cell.Append(c);
                endedWithPipe = false;
            }
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        cells.Add(cell.ToString());
        if (line.StartsWith('|')) cells.RemoveAt(0);
        if (endedWithPipe) cells.RemoveAt(cells.Count - 1);
        return cells.Select(value => value.Trim(' ', '\t')).ToList();
    }

    public static string EscapePipes(string value)
    {
        var output = new StringBuilder();
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '|' && slashes % 2 == 0) output.Append('\\');
            output.Append(c);
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        return output.ToString();
    }

    /// <summary>Spreadsheet (tab-separated) clipboard text as a table, with
    /// Markdown escaped (MarkdownTable.spreadsheet); null when not tabular.</summary>
    public static MarkdownTable? Spreadsheet(string source)
    {
        if (!source.Contains('\t', StringComparison.Ordinal)) return null;
        var text = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        void FinishCell()
        {
            row.Add(SpreadsheetEscape().Replace(cell.ToString().Replace('\n', ' '), @"\$1"));
            cell.Clear();
        }
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c == '"' && (quoted || cell.Length == 0))
            {
                if (quoted && index + 1 < text.Length && text[index + 1] == '"')
                {
                    cell.Append('"');
                    index++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (!quoted && c is '\t' or '\n')
            {
                FinishCell();
                if (c == '\n')
                {
                    rows.Add(row);
                    row = [];
                }
            }
            else
            {
                cell.Append(c);
            }
        }
        if (quoted) return null;
        if (cell.Length > 0 || row.Count > 0 || !text.EndsWith('\n'))
        {
            FinishCell();
            rows.Add(row);
        }
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        if (columns == 0) return null;
        return new MarkdownTable(rows.Select(r => r.Concat(Enumerable.Repeat(string.Empty, columns - r.Count))));
    }

    [GeneratedRegex(@"([\\`*_\[\]<>~])")]
    private static partial Regex SpreadsheetEscape();
}
