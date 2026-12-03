using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Text range positions in a table (macOS lays a table out as one paragraph
/// per cell, row by row, so a range can end part-way into a cell). Positions
/// are linear over the cells' Markdown (<see cref="TableRange"/>); the cells
/// are the TableView grid's bordered text blocks.
/// </summary>
internal sealed partial class BlockRow
{
    private (Grid Grid, MarkdownTable Table)? TableLayout =>
        Block.Kind == BlockKind.Table && _content.Child is Grid grid && grid.ActualHeight > 0 && MarkdownTable.Parse(Block.Text) is { } table
            ? (grid, table)
            : null;

    private static Border? CellAt(Grid grid, int row, int column) =>
        grid.Children.OfType<Border>().FirstOrDefault(cell => Grid.GetRow(cell) == row && Grid.GetColumn(cell) == column);

    /// <summary>The bounds of an element in the grid's coordinates.</summary>
    private static Rect Bounds(FrameworkElement element, UIElement grid)
    {
        var origin = element.TransformToVisual(grid).TransformPoint(default);
        return new Rect(origin.X, origin.Y, element.ActualWidth, element.ActualHeight);
    }

    /// <summary>
    /// The linear table position at a point: the row whose cells span the
    /// point's height, the column under it (or nearest across), then the
    /// nearest caret position on the cell text's nearest line. Above or below
    /// the grid: null when strict, else the start or end. Null when the point
    /// can't be resolved to a displayed cell (the caller then takes the table
    /// whole).
    /// </summary>
    private int? TableOffsetAt(Point point, UIElement relativeTo, bool strict)
    {
        if (TableLayout is not var (grid, table)) return null;
        var local = ReferenceEquals(relativeTo, grid) ? point : relativeTo.TransformToVisual(grid).TransformPoint(point);
        if (local.Y < 0 || local.Y > grid.ActualHeight)
        {
            if (strict) return null;
            return local.Y < 0 ? 0 : TableRange.Length(Block.Text);
        }
        Border? best = null;
        var bestDistance = double.MaxValue;
        foreach (var cell in grid.Children.OfType<Border>())
        {
            var bounds = Bounds(cell, grid);
            if (local.Y < bounds.Top || local.Y > bounds.Bottom) continue;
            var distance = local.X < bounds.Left ? bounds.Left - local.X : local.X > bounds.Right ? local.X - bounds.Right : 0;
            if (distance < bestDistance)
            {
                best = cell;
                bestDistance = distance;
            }
        }
        if (best is null || best.Child is not RichTextBlock text) return null;
        int row = Grid.GetRow(best), column = Grid.GetColumn(best);
        if (row >= table.Rows.Count || column >= table.Columns) return null;
        var display = NearestCharacter(text, grid.TransformToVisual(text).TransformPoint(local));
        if (display is null) return null;
        var source = InlineMarkdown.SourceOffset(InlineMarkdown.Parse(table.Rows[row][column]), display.Value);
        return TableRange.Position(table, row, column, source);
    }

    /// <summary>The caret position in a cell's text nearest to a point in its
    /// coordinates: the nearest line, then the nearest character edge on it.</summary>
    private static int? NearestCharacter(RichTextBlock text, Point point)
    {
        if (CellRuns(text) is not { Count: > 0 } runs) return null;
        var length = runs.Sum(run => run.Text.Length);
        if (length == 0) return 0;
        var rects = new Rect[length + 1];
        for (var k = 0; k <= length; k++)
        {
            var pointer = CellPointer(runs, k);
            if (pointer is null) return null;
            // A caret box (zero width) at each position, the end included.
            rects[k] = pointer.GetCharacterRect(LogicalDirection.Forward);
        }
        // The line: the one containing the point's height, else the nearest.
        var lineTop = rects.MinBy(rect => point.Y >= rect.Top && point.Y <= rect.Bottom ? 0 : Math.Min(Math.Abs(point.Y - rect.Top), Math.Abs(point.Y - rect.Bottom))).Top;
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var k = 0; k <= length; k++)
        {
            if (Math.Abs(rects[k].Top - lineTop) > 1) continue;
            var distance = Math.Abs(rects[k].X - point.X);
            if (distance < bestDistance)
            {
                best = k;
                bestDistance = distance;
            }
        }
        return best < 0 ? null : best;
    }

    /// <summary>A cell's displayed runs (TableView.Display: one paragraph of formatted runs).</summary>
    private static List<Run>? CellRuns(RichTextBlock text) => (text.Blocks.FirstOrDefault() as Paragraph)?.Inlines.OfType<Run>().ToList();

    /// <summary>The position before displayed character <paramref name="index"/> of a cell.</summary>
    private static TextPointer? CellPointer(List<Run> runs, int index)
    {
        var start = 0;
        foreach (var run in runs)
        {
            if (index <= start + run.Text.Length) return run.ContentStart.GetPositionAtOffset(index - start, LogicalDirection.Forward);
            start += run.Text.Length;
        }
        return runs.Count == 0 ? null : runs[^1].ContentEnd;
    }

    /// <summary>The display index of a cell's source offset (the first displayed
    /// character whose source is at or after it).</summary>
    private static int CellDisplayIndex(string cell, int source)
    {
        var display = 0;
        foreach (var run in InlineMarkdown.Parse(cell))
        {
            for (var k = 0; k < run.SourceOffsets.Length && k < run.Text.Length; k++)
            {
                if (run.SourceOffsets[k] >= source) return display + k;
            }
            display += run.Text.Length;
        }
        return display;
    }

    /// <summary>Test hook: a point (in this row's coordinates) just inside the
    /// end of <paramref name="needle"/> in the displayed cell that shows it.</summary>
    internal Point? TableCellPointForTest(string needle)
    {
        if (_content.Child is not Grid grid) return null;
        foreach (var cell in grid.Children.OfType<Border>())
        {
            if (cell.Child is not RichTextBlock text || CellRuns(text) is not { } runs) continue;
            var at = string.Concat(runs.Select(run => run.Text)).IndexOf(needle, StringComparison.Ordinal);
            if (at < 0 || needle.Length == 0) continue;
            var rect = CellPointer(runs, at + needle.Length)!.GetCharacterRect(LogicalDirection.Forward);
            return text.TransformToVisual(this).TransformPoint(new Point(rect.X - 1, rect.Top + rect.Height / 2));
        }
        return null;
    }

    /// <summary>Test hook: the link a click on the middle of <paramref name="needle"/>
    /// in a displayed cell follows (TableView.LinkAt), or null.</summary>
    internal (string Target, bool IsWiki)? CellLinkForTest(string needle)
    {
        if (_content.Child is not Grid grid || MarkdownTable.Parse(Block.Text) is not { } table) return null;
        foreach (var cell in grid.Children.OfType<Border>())
        {
            if (cell.Child is not RichTextBlock text || CellRuns(text) is not { } runs) continue;
            var at = string.Concat(runs.Select(run => run.Text)).IndexOf(needle, StringComparison.Ordinal);
            if (at < 0 || needle.Length == 0) continue;
            var rect = CellPointer(runs, at + needle.Length / 2)!.GetCharacterRect(LogicalDirection.Forward);
            return TableView.LinkAt(text, table.Rows[Grid.GetRow(cell)][Grid.GetColumn(cell)], new Point(rect.X + 1, rect.Top + rect.Height / 2));
        }
        return null;
    }

    /// <summary>The caret box at a linear table position.</summary>
    private Rect? TableOffsetRect(int offset, UIElement relativeTo)
    {
        if (TableLayout is not var (grid, table)) return null;
        var cells = TableRange.Cells(table);
        if (cells.Count == 0) return null;
        var (index, inner) = TableRange.Locate(cells, offset);
        if (CellAt(grid, index / table.Columns, index % table.Columns) is not { Child: RichTextBlock text }) return null;
        var display = CellDisplayIndex(cells[index], inner);
        var rect = new Rect(0, 0, 0, Math.Max(text.ActualHeight, 1));
        if (CellRuns(text) is { } runs && runs.Sum(run => run.Text.Length) is var length and > 0)
        {
            var position = Math.Min(display, length);
            var character = CellPointer(runs, position)?.GetCharacterRect(LogicalDirection.Forward);
            if (character is { } c) rect = new Rect(c.X, c.Y, 0, Math.Max(c.Height, 1));
        }
        var origin = text.TransformToVisual(relativeTo).TransformPoint(new Point(rect.X, rect.Y));
        return new Rect(origin.X, origin.Y, 0, rect.Height);
    }

    /// <summary>Highlights linear positions <paramref name="from"/>..<paramref name="to"/>
    /// in the cells they cover; empty clears every cell.</summary>
    private void HighlightTable(int from, int to)
    {
        if (Block.Kind != BlockKind.Table || _content.Child is not Grid grid || MarkdownTable.Parse(Block.Text) is not { } table) return;
        var cells = TableRange.Cells(table);
        var accent = Application.Current.Resources.TryGetValue("SystemAccentColor", out var value) && value is Windows.UI.Color color
            ? color
            : Microsoft.UI.Colors.SteelBlue;
        var start = 0;
        for (var index = 0; index < cells.Count; index++)
        {
            var end = start + cells[index].Length;
            if (CellAt(grid, index / table.Columns, index % table.Columns) is { Child: RichTextBlock text })
            {
                text.TextHighlighters.Clear();
                int a = Math.Max(from, start) - start, b = Math.Min(to, end) - start;
                if (to > from && b > a)
                {
                    int displayStart = CellDisplayIndex(cells[index], a), displayEnd = CellDisplayIndex(cells[index], b);
                    if (displayEnd > displayStart)
                    {
                        var highlighter = new TextHighlighter
                        {
                            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x60, accent.R, accent.G, accent.B)),
                            Foreground = text.Foreground,
                        };
                        highlighter.Ranges.Add(new TextRange { StartIndex = displayStart, Length = displayEnd - displayStart });
                        text.TextHighlighters.Add(highlighter);
                    }
                }
            }
            start = end + 1;
        }
    }
}
