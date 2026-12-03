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
