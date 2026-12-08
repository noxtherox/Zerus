using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// A pipe table edited as a grid (macOS MacRichTable): click a cell to edit
/// it, Tab / Shift+Tab move between cells (Tab past the last cell adds a
/// row), Enter commits, Esc cancels; the context menu inserts or removes
/// rows and columns, sets column alignment, or edits the Markdown source.
/// Every change goes through the editor as one undoable step; an unedited
/// table keeps its original bytes.
/// </summary>
internal static class TableView
{
    public static FrameworkElement Create(string source) => Create(source, null, null);

    public static FrameworkElement Create(string source, BlockRow? owner, (int Row, int Column)? startEditing)
    {
        if (MarkdownTable.Parse(source) is not { } table)
        {
            return new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap };
        }
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0, HorizontalAlignment = HorizontalAlignment.Left };
        for (var column = 0; column < table.Columns; column++)
        {
            // Widths from the web editor's <!-- zerus-table-widths --> comment, in points.
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = table.Widths is { } widths ? new GridLength(widths[column] * EditorStyle.Scale) : GridLength.Auto,
            });
        }
        for (var row = 0; row < table.Rows.Count; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var column = 0; column < table.Columns; column++)
            {
                var cell = new Border
                {
                    BorderBrush = BlockRow.Brush("DividerStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 0, column < table.Columns - 1 ? 1 : 0, row < table.Rows.Count - 1 ? 1 : 0),
                    Padding = new Thickness(10, 6, 10, 6),
                    MinWidth = 60,
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Child = Display(table, row, column),
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
                if (owner is not null)
                {
                    var (r, c) = (row, column);
                    cell.Tapped += (_, e) =>
                    {
                        e.Handled = true;
                        // Shift+click extends a text range into the cell (BlockRow.SourceOffsetAt).
                        if (BlockRow.IsDown(VirtualKey.Shift)) return;
                        // A link in the cell is followed, as in a text block (MacRichTable).
                        if (cell.Child is RichTextBlock shown && LinkAt(shown, table.Rows[r][c], e.GetPosition(shown)) is { } link)
                        {
                            owner.FollowLink(link.Target, link.IsWiki);
                            return;
                        }
                        Edit(owner, grid, table, r, c);
                    };
                    if (!owner.ReadOnly) cell.ContextFlyout = Menu(owner, table, r, c);
                }
            }
        }
        if (owner is not null && startEditing is { } start && start.Row < table.Rows.Count && start.Column < table.Columns)
        {
            // Once laid out, so the cell editor can take the cell's measured box.
            void Begin(object sender, RoutedEventArgs e)
            {
                grid.Loaded -= Begin;
                Edit(owner, grid, table, start.Row, start.Column);
            }
            grid.Loaded += Begin;
        }
        return grid;
    }

    /// <summary>A cell's text with its inline formatting and links
    /// (MacRichTable renderTableCell): a RichTextBlock of one paragraph, one
    /// run per formatted stretch, so a text range can hit-test and highlight
    /// characters in it (BlockRow.Table).</summary>
    private static RichTextBlock Display(MarkdownTable table, int row, int column)
    {
        var text = DisplayBlock(table, row, column);
        var paragraph = new Microsoft.UI.Xaml.Documents.Paragraph();
        foreach (var inline in InlineMarkdown.Parse(table.Rows[row][column]))
        {
            paragraph.Inlines.Add(BlockRow.StyledRun(inline));
        }
        if (paragraph.Inlines.Count == 0) paragraph.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = string.Empty });
        text.Blocks.Add(paragraph);
        return text;
    }

    /// <summary>The link under a point of a displayed cell, if any.</summary>
    internal static (string Target, bool IsWiki)? LinkAt(RichTextBlock shown, string cell, Windows.Foundation.Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X > shown.ActualWidth || point.Y > shown.ActualHeight) return null;
        var position = shown.GetPositionFromPoint(point);
        if (position is null || (shown.Blocks.FirstOrDefault() as Microsoft.UI.Xaml.Documents.Paragraph)?.Inlines is not { } inlines) return null;
        var runs = InlineMarkdown.Parse(cell);
        for (var index = 0; index < inlines.Count && index < runs.Count; index++)
        {
            if (inlines[index] is Microsoft.UI.Xaml.Documents.Run run
                && position.Offset >= run.ContentStart.Offset && position.Offset < run.ContentEnd.Offset
                && runs[index].Target is { Length: > 0 } target && !runs[index].Style.HasFlag(InlineStyle.Image))
            {
                return (target, runs[index].Style.HasFlag(InlineStyle.WikiLink));
            }
        }
        return null;
    }

    /// <summary>Inline formatting in a cell being edited (toolbar or shortcut):
    /// wraps the selection, or unwraps it when already wrapped.</summary>
    internal static void Format(TextBox box, string name)
    {
        var (open, close) = name switch
        {
            "bold" => ("**", "**"),
            "italic" => ("*", "*"),
            "underline" => ("<u>", "</u>"),
            "code" => ("`", "`"),
            "link" => ("[", "]()"),
            _ => (string.Empty, string.Empty),
        };
        if (open.Length == 0) return;
        var text = box.Text;
        var start = box.SelectionStart;
        var length = box.SelectionLength;
        if (start >= open.Length && start + length + close.Length <= text.Length
            && string.CompareOrdinal(text, start - open.Length, open, 0, open.Length) == 0
            && string.CompareOrdinal(text, start + length, close, 0, close.Length) == 0)
        {
            box.Text = text.Remove(start + length, close.Length).Remove(start - open.Length, open.Length);
            box.Select(start - open.Length, length);
            return;
        }
        box.Text = text[..start] + open + text[start..(start + length)] + close + text[(start + length)..];
        // A new link puts the caret where its address goes.
        if (name == "link") box.Select(start + open.Length + length + 2, 0);
        else box.Select(start + open.Length, length);
    }

    private static RichTextBlock DisplayBlock(MarkdownTable table, int row, int column) => new()
    {
        IsTextSelectionEnabled = false,
        FontSize = BlockRow.BodySize - 1,
        FontWeight = row == 0 ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = table.Widths is { } widths ? Math.Max(40, widths[column] * EditorStyle.Scale - 20) : 320,
        Foreground = BlockRow.Brush("TextFillColorPrimaryBrush"),
        TextAlignment = table.Alignments[column] switch
        {
            TableAlignment.Center => TextAlignment.Center,
            TableAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        },
    };

    /// <summary>Edits one cell in place with its Markdown source.</summary>
    private static void Edit(BlockRow owner, Grid grid, MarkdownTable table, int row, int column)
    {
        if (owner.ReadOnly) return;
        if (grid.Children.OfType<Border>().FirstOrDefault(cell => Grid.GetRow(cell) == row && Grid.GetColumn(cell) == column) is not { } host) return;
        var shown = host.Child;
        var padding = host.Padding;
        // The editor takes the cell's exact box: the column and row keep their
        // size, so the table doesn't jump as a cell opens or closes. Its own
        // border and padding stand in for the cell's padding; wrapping keeps a
        // long cell inside its column (and drops the clear button).
        var box = new TextBox
        {
            Text = table.Rows[row][column],
            FontSize = BlockRow.BodySize - 1,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(Math.Max(0, padding.Left - 1), Math.Max(0, padding.Top - 1), Math.Max(0, padding.Right - 1), Math.Max(0, padding.Bottom - 1)),
            BorderThickness = new Thickness(1),
            TextAlignment = table.Alignments[column] switch
            {
                TableAlignment.Center => TextAlignment.Center,
                TableAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left,
            },
        };
        if (host.ActualWidth > 0)
        {
            box.Width = host.ActualWidth - host.BorderThickness.Left - host.BorderThickness.Right;
            box.MinHeight = host.ActualHeight - host.BorderThickness.Top - host.BorderThickness.Bottom;
        }
        else
        {
            box.MinWidth = 120;
        }
        host.Padding = new Thickness(0);
        host.Child = box;
        owner.CellEditor = box;
        var finished = false;
        void Finish(bool commit, int nextRow, int nextColumn)
        {
            if (finished) return;
            finished = true;
            if (owner.CellEditor == box) owner.CellEditor = null;
            var changed = false;
            if (commit && box.Text != table.Rows[row][column])
            {
                // Cells are one line; pipes are escaped when written.
                table.Rows[row][column] = box.Text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
                changed = true;
            }
            if (nextRow >= table.Rows.Count)
            {
                table.InsertRow(table.Rows.Count);
                changed = true;
            }
            if (changed)
            {
                owner.ReplaceTable(table.Markdown, nextRow >= 0 ? (nextRow, nextColumn) : null);
                return;
            }
            // Nothing changed: the cell goes back to its text in place, and
            // Tab moves on in the same grid, instead of re-rendering the
            // whole table (which flickered as the caret left it).
            host.Padding = padding;
            host.Child = shown;
            if (nextRow >= 0) Edit(owner, grid, table, nextRow, nextColumn);
        }
        box.PreviewKeyDown += (_, e) =>
        {
            // Formatting shortcuts in the cell (Ctrl+B/I/U/E/K).
            if (!BlockRow.IsDown(VirtualKey.Control) || BlockRow.IsDown(VirtualKey.Shift) || BlockRow.IsDown(VirtualKey.Menu)) return;
            var name = e.Key switch
            {
                VirtualKey.B => "bold",
                VirtualKey.I => "italic",
                VirtualKey.U => "underline",
                VirtualKey.E => "code",
                VirtualKey.K => "link",
                _ => null,
            };
            if (name is null) return;
            e.Handled = true;
            Format(box, name);
        };
        box.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case VirtualKey.Tab:
                    e.Handled = true;
                    var shift = BlockRow.IsDown(VirtualKey.Shift);
                    var index = row * table.Columns + column + (shift ? -1 : 1);
                    if (index < 0) index = 0;
                    Finish(true, index / table.Columns, index % table.Columns);
                    break;
                case VirtualKey.Enter:
                    e.Handled = true;
                    Finish(true, -1, -1);
                    // Ctrl+Enter: Continue After Code or Table (MacMarkdown exitCode).
                    if (BlockRow.IsDown(VirtualKey.Control)) owner.ContinueAfter();
                    break;
                case VirtualKey.Escape:
                    e.Handled = true;
                    Finish(false, -1, -1);
                    break;
            }
        };
        box.LostFocus += (_, _) => Finish(true, -1, -1);
        // Spreadsheet cells pasted into a cell fill the grid from there (MacTableClipboard).
        box.Paste += async (_, e) =>
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
            e.Handled = true;
            string text;
            try
            {
                text = await content.GetTextAsync();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return;
            }
            if (finished) return;
            MarkdownTable? pasted;
            try
            {
                pasted = MarkdownTable.Spreadsheet(text);
            }
            catch (Zerus.Core.NoteOperationException error)
            {
                // An unfinished quoted cell (MacTableClipboard.spreadsheet).
                owner.ReportProblem(error.Message);
                return;
            }
            if (pasted is null)
            {
                var start = box.SelectionStart;
                var single = text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
                box.Text = box.Text.Remove(start, box.SelectionLength).Insert(start, single);
                box.Select(start + single.Length, 0);
                return;
            }
            if (box.Text != table.Rows[row][column]) table.Rows[row][column] = box.Text;
            if (!table.PasteGrid(pasted, row, column))
            {
                owner.ReportProblem("This paste would exceed 10,000 table cells. Paste a smaller selection.");
                return;
            }
            finished = true;
            owner.ReplaceTable(table.Markdown, (row, column));
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
    }

    private static MenuFlyout Menu(BlockRow owner, MarkdownTable table, int row, int column)
    {
        var menu = new MenuFlyout();
        void Add(string text, Action<MarkdownTable> change)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) =>
            {
                var copy = MarkdownTable.Parse(table.Markdown)!;
                change(copy);
                owner.ReplaceTable(copy.Markdown, null);
            };
            menu.Items.Add(item);
        }
        Add("Insert Row Above", t => t.InsertRow(Math.Max(1, row)));
        Add("Insert Row Below", t => t.InsertRow(row + 1));
        if (row > 0) Add("Move Row Up", t => t.MoveRow(row, row - 1));
        if (row < table.Rows.Count - 1) Add("Move Row Down", t => t.MoveRow(row, row + 1));
        if (table.Rows.Count > 1) Add("Delete Row", t => t.RemoveRow(row));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Insert Column Left", t => t.InsertColumn(column));
        Add("Insert Column Right", t => t.InsertColumn(column + 1));
        if (column > 0) Add("Move Column Left", t => t.MoveColumn(column, column - 1));
        if (column < table.Columns - 1) Add("Move Column Right", t => t.MoveColumn(column, column + 1));
        if (table.Columns > 1) Add("Delete Column", t => t.RemoveColumn(column));
        menu.Items.Add(new MenuFlyoutSeparator());
        // Column widths (MarkdownTable.setWidth, 80–720 points, stored in the width comment).
        var width = new MenuFlyoutSubItem { Text = "Column Width" };
        var current = table.Widths?[column] ?? 160;
        foreach (var (label, value) in new[] { ("Narrow (120)", 120), ("Medium (200)", 200), ("Wide (320)", 320), ("Extra wide (480)", 480), ("Narrower", current - 40), ("Wider", current + 40) })
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) =>
            {
                var copy = MarkdownTable.Parse(table.Markdown)!;
                copy.SetWidth(column, value);
                owner.ReplaceTable(copy.Markdown, null);
            };
            width.Items.Add(item);
        }
        if (table.Widths is not null)
        {
            width.Items.Add(new MenuFlyoutSeparator());
            var reset = new MenuFlyoutItem { Text = "Reset Column Widths" };
            reset.Click += (_, _) =>
            {
                var copy = MarkdownTable.Parse(table.Markdown)!;
                copy.ResetWidths();
                owner.ReplaceTable(copy.Markdown, null);
            };
            width.Items.Add(reset);
        }
        menu.Items.Add(width);
        menu.Items.Add(new MenuFlyoutSeparator());
        var align = new MenuFlyoutSubItem { Text = "Align Column" };
        foreach (var alignment in Enum.GetValues<TableAlignment>())
        {
            var item = new MenuFlyoutItem { Text = alignment.ToString() };
            item.Click += (_, _) =>
            {
                var copy = MarkdownTable.Parse(table.Markdown)!;
                copy.Alignments[column] = alignment;
                owner.ReplaceTable(copy.Markdown, null);
            };
            align.Items.Add(item);
        }
        menu.Items.Add(align);
        menu.Items.Add(new MenuFlyoutSeparator());
        var source = new MenuFlyoutItem { Text = "Edit as Markdown" };
        source.Click += (_, _) => owner.BeginEdit(0);
        menu.Items.Add(source);
        // The table sheet's Copy Markdown (MacTableEditor).
        var copy = new MenuFlyoutItem { Text = "Copy Markdown" };
        copy.Click += (_, _) =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(table.Markdown.Replace("\n", "\r\n", StringComparison.Ordinal));
            try
            {
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                App.Log(error);
            }
        };
        menu.Items.Add(copy);
        return menu;
    }
}
