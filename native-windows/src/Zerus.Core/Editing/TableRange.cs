namespace Zerus.Core.Editing;

/// <summary>
/// Positions in a table for a text range spanning blocks. The Mac's text
/// view lays a table out as one paragraph per cell, row by row
/// (MacRichTable.render: each cell's text then a terminator), so a range can
/// end part-way into a cell. Here a table position is a linear offset over the
/// cells' Markdown in that order, each followed by one terminator: cell
/// <c>k</c> starts at the sum of the earlier cells' lengths plus <c>k</c>.
/// </summary>
public static class TableRange
{
    /// <summary>The cells shown, row by row (rows can hold extra cells past the header's columns).</summary>
    public static List<string> Cells(MarkdownTable table) =>
        table.Rows.SelectMany(row => row.Take(table.Columns)).ToList();

    /// <summary>The linear length of a table block's text (its end position), or
    /// null when it isn't a table.</summary>
    public static int? Length(string tableText) =>
        MarkdownTable.Parse(tableText) is { } table ? Cells(table).Sum(cell => cell.Length + 1) : null;

    /// <summary>The linear position of an offset in a cell's Markdown.</summary>
    public static int Position(MarkdownTable table, int row, int column, int offset)
    {
        var cells = Cells(table);
        var index = Math.Clamp(row * table.Columns + column, 0, cells.Count - 1);
        return cells.Take(index).Sum(cell => cell.Length + 1) + Math.Clamp(offset, 0, cells[index].Length);
    }

    /// <summary>The cell (row-major index) and offset in it for a linear
    /// position; a terminator counts as the end of its cell.</summary>
    public static (int Cell, int Offset) Locate(List<string> cells, int position)
    {
        var start = 0;
        for (var index = 0; index < cells.Count; index++)
        {
            if (position <= start + cells[index].Length) return (index, Math.Max(0, position - start));
            start += cells[index].Length + 1;
        }
        return (cells.Count - 1, cells.Count == 0 ? 0 : cells[^1].Length);
    }

    /// <summary>The selected cells' text from <paramref name="from"/> to
    /// <paramref name="to"/>, each cell its own paragraph (MacClipboard.selection
    /// drops the table structure of a partly selected table); empty cells are
    /// left out and cut cells keep their inline formatting (InlineMarkdown.Slice).</summary>
    public static string CopyCells(MarkdownTable table, int from, int to, string newline)
    {
        var cells = Cells(table);
        var (first, firstOffset) = Locate(cells, from);
        var (last, lastOffset) = Locate(cells, Math.Max(from, to));
        var parts = new List<string>();
        for (var index = first; index <= last; index++)
        {
            var cell = cells[index];
            var start = index == first ? firstOffset : 0;
            var end = index == last ? lastOffset : cell.Length;
            var part = InlineMarkdown.Slice(cell, start, end);
            if (part.Length > 0) parts.Add(part);
        }
        return string.Join(newline + newline, parts);
    }

    /// <summary>MacTableClipboard.selection: a range over the whole table, whole
    /// rows, or complete adjacent cells of one row copies as a grid — a table
    /// (for the rich and Zerus formats) and tab-separated cell text (quoted
    /// like a spreadsheet when a cell holds a tab, line break or quote).
    /// Partial cells and irregular cross-row ranges return null (ordinary text copy).</summary>
    public static (MarkdownTable Table, string Tsv)? Grid(MarkdownTable table, int from, int to)
    {
        var cells = Cells(table);
        var columns = table.Columns;
        var total = cells.Sum(cell => cell.Length + 1);
        if (to <= from || cells.Count == 0) return null;
        var starts = new List<int>(cells.Count);
        var at = 0;
        foreach (var cell in cells)
        {
            starts.Add(at);
            at += cell.Length + 1;
        }
        // Cells the range touches (each cell with its terminator).
        var touched = Enumerable.Range(0, cells.Count).Where(index => starts[index] < to && starts[index] + cells[index].Length + 1 > from).ToList();
        if (touched.Count == 0) return null;
        var whole = from == 0 && to >= total - 1;
        int first = touched[0], last = touched[^1];
        if (!(touched.Count > 1 || whole) || from != starts[first] || to < starts[last] + cells[last].Length) return null;
        int firstRow = first / columns, firstColumn = first % columns, lastRow = last / columns, lastColumn = last % columns;
        if (!whole && firstRow != lastRow && !(firstColumn == 0 && lastColumn == columns - 1)) return null;
        var picked = firstRow == lastRow && !whole ? Enumerable.Range(firstColumn, lastColumn - firstColumn + 1).ToList() : Enumerable.Range(0, columns).ToList();
        var rows = whole ? Enumerable.Range(0, table.Rows.Count).ToList() : Enumerable.Range(firstRow, lastRow - firstRow + 1).ToList();
        var copied = whole ? table : new MarkdownTable(
            rows.Select(row => picked.Select(column => table.Rows[row][column])),
            picked.Select(column => table.Alignments[column]),
            table.Newline,
            widths: table.Widths is { } widths ? picked.Select(column => widths[column]) : null);
        var tsv = string.Join("\n", rows.Select(row => string.Join("\t", picked.Select(column => SpreadsheetCell(table.Rows[row][column])))));
        return (copied, tsv);
    }

    /// <summary>A cell's shown text for spreadsheet transport (line breaks kept, quoted when needed).</summary>
    private static string SpreadsheetCell(string markdown)
    {
        var lines = System.Text.RegularExpressions.Regex.Replace(markdown, @"(?i)<br\s*/?>", "\n");
        var value = string.Concat(InlineMarkdown.Parse(lines).Select(run => run.Text));
        return value.Contains('\t', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }

    /// <summary>Deletes cell text from <paramref name="from"/> to
    /// <paramref name="to"/> keeping the grid (MacRichTable.replacing): cells
    /// wholly inside are emptied, the cut cells keep their outside text, and
    /// <paramref name="appendToFirst"/> (the rest of a following text block)
    /// joins the first cut cell. Returns the table's new Markdown.</summary>
    public static string ClearCells(MarkdownTable table, int from, int to, string appendToFirst = "")
    {
        var cells = Cells(table);
        var (first, firstOffset) = Locate(cells, from);
        var (last, lastOffset) = Locate(cells, Math.Max(from, to));
        var columns = table.Columns;
        string Get(int index) => table.Rows[index / columns][index % columns];
        void Set(int index, string value) => table.Rows[index / columns][index % columns] = value;
        if (first == last)
        {
            var cell = Get(first);
            Set(first, cell[..firstOffset] + appendToFirst + cell[lastOffset..]);
        }
        else
        {
            Set(first, Get(first)[..firstOffset] + appendToFirst);
            for (var index = first + 1; index < last; index++) Set(index, string.Empty);
            Set(last, Get(last)[lastOffset..]);
        }
        return table.Markdown;
    }
}
