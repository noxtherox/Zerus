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
    private readonly List<int>? _originalWidths;
    private readonly string _originalMarker;

    public MarkdownTable(IEnumerable<IEnumerable<string>> rows, IEnumerable<TableAlignment>? alignments = null, string newline = "\n", string? original = null,
        IEnumerable<int>? widths = null, string widthMarker = "")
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
        var givenWidths = widths?.ToList();
        Widths = givenWidths is not null && givenWidths.Count == columns ? givenWidths : null;
        WidthMarker = widthMarker;
        _originalWidths = Widths is null ? null : [.. Widths];
        _originalMarker = widthMarker;
    }

    /// <summary>Column widths in points from the web editor's
    /// <c>&lt;!-- zerus-table-widths: … --&gt;</c> comment, or null.</summary>
    public List<int>? Widths { get; private set; }

    /// <summary>The width comment as written (with any blank lines up to the
    /// table), kept verbatim while the widths are unchanged.</summary>
    public string WidthMarker { get; private set; }

    public List<List<string>> Rows { get; }
    public List<TableAlignment> Alignments { get; }
    public string Newline { get; }
    public int Columns => Rows[0].Count;

    /// <summary>The table's Markdown; the original bytes when nothing changed.</summary>
    public string Markdown
    {
        get
        {
            var sameWidths = Widths is null ? _originalWidths is null : _originalWidths is not null && Widths.SequenceEqual(_originalWidths);
            if (_original is not null && Alignments.SequenceEqual(_originalAlignments) && sameWidths && WidthMarker == _originalMarker
                && Rows.Count == _originalRows.Count && Rows.Zip(_originalRows).All(pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal)))
            {
                return _original;
            }
            var marker = sameWidths && WidthMarker.Length > 0
                ? WidthMarker
                : Widths is null ? string.Empty : "<!-- zerus-table-widths: " + string.Join(",", Widths.Select(width => width.ToString(System.Globalization.CultureInfo.InvariantCulture))) + " -->" + Newline;
            static string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells.Select(EscapePipes)) + " |";
            return marker + string.Join(Newline, new[] { Row(Rows[0]), Row(Alignments.Select(Delimiter)) }.Concat(Rows.Skip(1).Select(Row)));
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
            Widths?.AddRange(Enumerable.Repeat(160, extra));
            foreach (var row in Rows) row.AddRange(Enumerable.Repeat(string.Empty, Math.Max(0, Columns - row.Count)));
        }
    }

    public void InsertColumn(int index)
    {
        index = Math.Clamp(index, 0, Columns);
        foreach (var row in Rows) row.Insert(index, string.Empty);
        Alignments.Insert(index, TableAlignment.Automatic);
        Widths?.Insert(index, 160);
    }

    public void RemoveColumn(int index)
    {
        if (Columns <= 1 || index < 0 || index >= Columns) return;
        foreach (var row in Rows) row.RemoveAt(index);
        Alignments.RemoveAt(index);
        Widths?.RemoveAt(index);
    }

    /// <summary>MarkdownTable.setWidth: 80–720 points; other columns get 160 when none were set.</summary>
    public void SetWidth(int column, int width)
    {
        if (column < 0 || column >= Columns) return;
        Widths ??= Enumerable.Repeat(160, Columns).ToList();
        Widths[column] = Math.Clamp(width, 80, 720);
    }

    /// <summary>Removes the width comment.</summary>
    public void ResetWidths()
    {
        Widths = null;
        WidthMarker = string.Empty;
    }

    /// <summary>MacTableBlock.moveRow (a body row promoted to header keeps its extra cells).</summary>
    public bool MoveRow(int from, int to)
    {
        if (from < 0 || from >= Rows.Count || to < 0 || to >= Rows.Count || from == to) return false;
        var row = Rows[from];
        Rows.RemoveAt(from);
        Rows.Insert(to, row);
        if (Columns > Alignments.Count)
        {
            var extra = Columns - Alignments.Count;
            Alignments.AddRange(Enumerable.Repeat(TableAlignment.Automatic, extra));
            Widths?.AddRange(Enumerable.Repeat(160, extra));
        }
        foreach (var each in Rows) each.AddRange(Enumerable.Repeat(string.Empty, Math.Max(0, Columns - each.Count)));
        return true;
    }

    public bool MoveColumn(int from, int to)
    {
        if (from < 0 || from >= Columns || to < 0 || to >= Columns || from == to) return false;
        foreach (var row in Rows)
        {
            var cell = row[from];
            row.RemoveAt(from);
            row.Insert(to, cell);
        }
        var alignment = Alignments[from];
        Alignments.RemoveAt(from);
        Alignments.Insert(to, alignment);
        if (Widths is not null)
        {
            var width = Widths[from];
            Widths.RemoveAt(from);
            Widths.Insert(to, width);
        }
        return true;
    }

    /// <summary>Most cells a spreadsheet paste may produce (MacTableClipboard).</summary>
    public const int PasteCellLimit = 10_000;

    /// <summary>MacTableClipboard.pasting: writes <paramref name="pasted"/>'s
    /// cells starting at (<paramref name="row"/>, <paramref name="column"/>),
    /// adding rows and columns as needed. Returns false (unchanged) when the
    /// table would exceed <see cref="PasteCellLimit"/> cells.</summary>
    public bool PasteGrid(MarkdownTable pasted, int row, int column)
    {
        row = Math.Clamp(row, 0, Rows.Count);
        column = Math.Clamp(column, 0, Columns);
        var totalRows = Math.Max(Rows.Count, row + pasted.Rows.Count);
        var totalColumns = Math.Max(Columns, column + pasted.Columns);
        if ((long)totalRows * totalColumns > PasteCellLimit) return false;
        while (Columns < totalColumns) InsertColumn(Columns);
        while (Rows.Count < totalRows) InsertRow(Rows.Count);
        for (var r = 0; r < pasted.Rows.Count; r++)
        {
            for (var c = 0; c < pasted.Columns; c++)
            {
                Rows[row + r][column + c] = pasted.Rows[r][c];
            }
        }
        return true;
    }

    /// <summary>Parses a table block's source (header, delimiter, rows).
    /// Returns null when it isn't a GFM table.</summary>
    public static MarkdownTable? Parse(string source)
    {
        var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        // An optional width comment, then blank lines, before the header.
        List<int>? widths = null;
        var marker = string.Empty;
        if (lines.Count > 0 && WidthComment(lines[0]) is { } parsed)
        {
            var skip = 1;
            while (skip < lines.Count && lines[skip].Trim(' ', '\t').Length == 0) skip++;
            marker = ExactPrefix(source, skip);
            lines.RemoveRange(0, skip);
            widths = parsed;
        }
        if (lines.Count < 2) return null;
        var header = SplitRow(lines[0]);
        var delimiter = SplitRow(lines[1]);
        if (header.Count == 0 || header.Count != delimiter.Count || !delimiter.All(cell => DelimiterCell().IsMatch(cell))) return null;
        var alignments = delimiter.Select(cell => cell.StartsWith(':') ? (cell.EndsWith(':') ? TableAlignment.Center : TableAlignment.Left) : cell.EndsWith(':') ? TableAlignment.Right : TableAlignment.Automatic);
        var rows = new List<List<string>> { header };
        rows.AddRange(lines.Skip(2).Select(SplitRow));
        if (widths is not null && widths.Count != header.Count) widths = null;
        return new MarkdownTable(rows, alignments, newline, source.TrimEnd('\r', '\n'), widths, marker);
    }

    /// <summary>The first <paramref name="count"/> lines of <paramref name="source"/> with their endings.</summary>
    private static string ExactPrefix(string source, int count)
    {
        var end = 0;
        for (var line = 0; line < count && end < source.Length; line++)
        {
            var newline = source.IndexOf('\n', end);
            end = newline < 0 ? source.Length : newline + 1;
        }
        return source[..end];
    }

    [GeneratedRegex(@"^<!--\s*zerus-table-widths:\s*[0-9]+(?:\s*,\s*[0-9]+)*\s*-->$")]
    private static partial Regex WidthCommentPattern();

    /// <summary>MarkdownTable.parseWidths: every width must be 80–720.</summary>
    public static List<int>? WidthComment(string line)
    {
        line = line.Trim(' ', '\t');
        if (!WidthCommentPattern().IsMatch(line)) return null;
        var start = line.IndexOf("zerus-table-widths:", StringComparison.Ordinal) + "zerus-table-widths:".Length;
        var end = line.IndexOf("-->", StringComparison.Ordinal);
        var widths = new List<int>();
        foreach (var token in line[start..end].Split(','))
        {
            if (!int.TryParse(token.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var width) || width < 80 || width > 720) return null;
            widths.Add(width);
        }
        return widths.Count > 0 ? widths : null;
    }

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex DelimiterCell();

    /// <summary>MarkdownTable.splitRow: cells between unescaped pipes; an
    /// escaped pipe becomes a literal pipe in the cell.</summary>
    public static List<string> SplitRow(string line)
    {
        // trimmingCharacters(in: .whitespaces): tabs and every space separator (Zs), NBSP included.
        line = AppleText.TrimWhitespace(line);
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
        return cells.Select(AppleText.TrimWhitespace).ToList();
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

    /// <summary>The Mac's refusal for a spreadsheet selection whose quoted cell
    /// never closes (MacTableClipboard.spreadsheet).</summary>
    public const string UnfinishedQuotedCell = "The spreadsheet selection has an unfinished quoted cell. Copy it again or use Paste and Match Style.";

    /// <summary>Spreadsheet (tab-separated) clipboard text as a table, with
    /// Markdown escaped and a line break inside a cell written as <c>&lt;br&gt;</c>
    /// (MacTableClipboard.spreadsheet over MacMarkdown.tableCellMarkdown); null
    /// when not tabular. An unfinished quoted cell throws a
    /// <see cref="NoteOperationException"/> with the Mac's message. With
    /// <paramref name="requireTabbedRows"/> (automatic paste detection), text is
    /// only tabular when every row has a tab, so prose with a stray tab stays
    /// text, and an unfinished quote returns null instead of throwing.</summary>
    public static MarkdownTable? Spreadsheet(string source, bool requireTabbedRows = false)
    {
        if (!source.Contains('\t', StringComparison.Ordinal)) return null;
        var text = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        void FinishCell()
        {
            row.Add(string.Join("<br>", cell.ToString().Split(['\n', '\u2028', '\u2029']).Select(line => SpreadsheetEscape().Replace(line, @"\$1"))));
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
        if (quoted)
        {
            if (requireTabbedRows) return null;
            throw new NoteOperationException(UnfinishedQuotedCell);
        }
        if (cell.Length > 0 || row.Count > 0 || !text.EndsWith('\n'))
        {
            FinishCell();
            rows.Add(row);
        }
        if (requireTabbedRows && rows.Any(r => r.Count < 2)) return null;
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        if (columns == 0) return null;
        return new MarkdownTable(rows.Select(r => r.Concat(Enumerable.Repeat(string.Empty, columns - r.Count))));
    }

    [GeneratedRegex(@"([\\`*_\[\]<>~])")]
    private static partial Regex SpreadsheetEscape();
}
