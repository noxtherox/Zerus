using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>
/// The Kanban layout (<c>MacCollectionBody.board</c>, <c>MacBoardInteraction</c>):
/// a column per value of the Group by property, "No value" first. Dragging
/// a card to another column (or "Move to column" in its menu) sets that
/// property through the bulk planner (<see cref="CollectionData.MoveCards"/>):
/// a selected card carries every selected card of the board, and several
/// cards (or a move with skipped notes) are reviewed first. The arrows in a
/// column header, or dragging a header onto another column, reorder the
/// columns, stored in the view. Every card has the note menu.
/// </summary>
internal sealed partial class CollectionBoardView : UserControl
{
    private const string DragPrefix = "zerus-board-card:";
    private const string ColumnDragPrefix = "zerus-board-column:";
    private readonly CollectionData _data;
    private readonly PropertyDefinition? _field;
    private readonly List<CollectionGroup> _columns = [];
    private List<string>? _dragging;
    // A column header being dragged (MacBoardTransfer .column); null for No value.
    private (string? Value, bool Active) _draggingColumn;
    private bool _moving;

    public CollectionBoardView(CollectionData data)
    {
        _data = data;
        _field = CollectionBoard.Field(data.Fields, data.Controller.Layout);
        if (_field is null)
        {
            Content = CollectionCards.Empty("Choose a grouping property", "Use Group by to create columns from a single-value property.");
            return;
        }
        _columns = CollectionBoard.Columns(data.Notes, _field, data.Controller.Layout);
        if (App.Automation) TestMoveColumn = MoveColumn;
        var board = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15, Padding = new Thickness(16) };
        for (var index = 0; index < _columns.Count; index++)
        {
            board.Children.Add(Column(index));
        }
        Content = new ScrollViewer
        {
            Content = board,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    private string Title(string? value) => CollectionCards.ColumnTitle(value, _field!, _data.Vault);

    private Border Column(int index)
    {
        var column = _columns[index];
        var title = Title(column.Value);
        var panel = new StackPanel { Spacing = 10 };
        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = CollectionCards.Text(title, "BodyStrongTextBlockStyle");
        name.MaxWidth = 150;
        name.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(name);
        var count = CollectionCards.Text(CollectionCards.Count(column.Notes.Count), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(count, 1);
        header.Children.Add(count);
        var left = CollectionCards.IconButton("", "Move column " + title + " left", () => Reorder(index, -1), index > 0);
        Grid.SetColumn(left, 2);
        header.Children.Add(left);
        var right = CollectionCards.IconButton("", "Move column " + title + " right", () => Reorder(index, 1), index < _columns.Count - 1);
        Grid.SetColumn(right, 3);
        header.Children.Add(right);
        // Dragging the header onto another column moves it there (reorderBoardDrop).
        header.CanDrag = true;
        header.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        header.DragStarting += (_, args) =>
        {
            _draggingColumn = (column.Value, true);
            args.Data.SetText(ColumnDragPrefix + (column.Value ?? string.Empty));
            args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        header.DropCompleted += (_, _) => _draggingColumn = default;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title + " column header");
        ToolTipService.SetToolTip(name, "Drag to reorder columns");
        panel.Children.Add(header);
        foreach (var note in column.Notes)
        {
            panel.Children.Add(Card(note));
        }
        panel.Children.Add(new Border { Height = 70 });
        var frame = new Border
        {
            Child = panel,
            Width = 260,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10),
            Background = Brush("SubtleFillColorSecondaryBrush"),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Top,
            AllowDrop = true,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(frame, $"{title} column, {column.Notes.Count} notes");
        frame.DragOver += (_, args) =>
        {
            if (_draggingColumn.Active)
            {
                var other = !_moving && !Equals(_draggingColumn.Value, column.Value);
                args.AcceptedOperation = other ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
                if (other)
                {
                    args.DragUIOverride.Caption = "Move column here";
                    frame.BorderBrush = Brush("AccentFillColorDefaultBrush");
                }
                return;
            }
            if (_dragging is { } paths && !_moving && Accepts(paths, column.Value))
            {
                args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                args.DragUIOverride.Caption = "Move to " + title;
                frame.BorderBrush = Brush("AccentFillColorDefaultBrush");
            }
            else
            {
                args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
            }
        };
        frame.DragLeave += (_, _) => frame.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        frame.Drop += async (_, _) =>
        {
            frame.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (_draggingColumn.Active)
            {
                var source = _draggingColumn.Value;
                _draggingColumn = default;
                MoveColumn(source, column.Value);
                return;
            }
            if (_dragging is { } paths)
            {
                _dragging = null;
                await MoveAsync(paths, column.Value);
            }
        };
        return frame;
    }

    /// <summary><c>acceptsBoardDrop</c>: another column, and at least one
    /// of the notes isn't in it already.</summary>
    private bool Accepts(List<string> paths, string? target) =>
        paths.Any(path => CollectionBoard.Accepts(_data.Notes, _columns, _field!, path, target));

    /// <summary>A draggable card. Clicking opens the note (or toggles it while
    /// selecting, or with Ctrl); the ⋯ menu opens it or moves it — with the
    /// other selected cards — to another column without dragging.</summary>
    private Grid Card(ScannedNote note)
    {
        var content = CollectionCards.CardContent(note, _data);
        content.Margin = new Thickness(0, 0, 22, 0);
        var card = new Border
        {
            Child = content,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CanDrag = true,
        };
        card.DragStarting += (_, args) =>
        {
            _dragging = _data.Selection(note.Path, _data.Notes);
            args.Data.SetText(DragPrefix + string.Join("\n", _dragging));
            args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        card.DropCompleted += (_, _) => _dragging = null;
        card.Tapped += (_, _) => _data.Activate(note.Path);
        CollectionCards.Restyle(card, _data.Selected().Contains(note.Path));
        _data.Mark(note.Path, card);
        Button? more = null;
        more = CollectionCards.IconButton("", "Actions for " + note.Title, () => CollectionCards.NoteMenu(_data, note, () => BoardItems(note)).ShowAt(more!));
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Top;
        more.Margin = new Thickness(0, 6, 6, 0);
        CollectionCards.AttachNoteMenu(card, _data, note, () => BoardItems(note));
        var grid = new Grid();
        grid.Children.Add(card);
        grid.Children.Add(more);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, note.Title);
        return grid;
    }

    /// <summary>The board's items after the note menu: Open note,
    /// Select/Deselect (keyboard and screen-reader users can't Ctrl-click a
    /// card) and Move to column, which moves every selected card with it.</summary>
    private List<MenuFlyoutItemBase> BoardItems(ScannedNote note)
    {
        var open = new MenuFlyoutItem { Text = "Open note" };
        open.Click += (_, _) => _data.Open(note.Path);
        var select = new MenuFlyoutItem { Text = _data.Selected().Contains(note.Path) ? "Deselect" : "Select" };
        select.Click += (_, _) => _data.Toggle(note.Path);
        var paths = _data.Selection(note.Path, _data.Notes);
        var move = new MenuFlyoutSubItem
        {
            Text = paths.Count > 1 ? string.Create(System.Globalization.CultureInfo.CurrentCulture, $"Move {paths.Count} notes to column") : "Move to column",
        };
        foreach (var column in _columns)
        {
            var target = column.Value;
            var item = new MenuFlyoutItem { Text = Title(target), IsEnabled = Accepts(paths, target) };
            item.Click += async (_, _) => await MoveAsync(paths, target);
            move.Items.Add(item);
        }
        return [open, select, move];
    }

    /// <summary>UI tests: a column drop (drags can't be automated).</summary>
    internal static Action<string?, string?>? TestMoveColumn { get; private set; }

    /// <summary><c>reorderBoardDrop</c>: the dragged column takes the
    /// target column's place.</summary>
    private void MoveColumn(string? source, string? target)
    {
        if (_moving || _field is null || Equals(source, target)) return;
        var from = _columns.FindIndex(column => column.Value == source);
        var to = _columns.FindIndex(column => column.Value == target);
        if (from < 0 || to < 0) return;
        Reorder(from, to - from);
    }

    private void Reorder(int index, int offset)
    {
        if (_moving || _field is null || index + offset < 0 || index + offset >= _columns.Count) return;
        try
        {
            var layout = CollectionBoard.ReorderColumns(_data.Controller.Layout, _field, _columns, _columns[index].Value, _columns[index + offset].Value);
            _data.Controller.SetLayout(layout);
        }
        catch (NoteOperationException error)
        {
            _data.Report(InfoBarSeverity.Error, error.Message, null);
        }
    }

    /// <summary><c>receive</c>: hands the cards and target column to the
    /// window, which plans the change with the bulk planner, reviews several
    /// cards (or skipped ones) and records Organization history.</summary>
    private async Task MoveAsync(List<string> paths, string? target)
    {
        if (_moving || _field is not { } field || !Accepts(paths, target)) return;
        _moving = true;
        try
        {
            await _data.MoveCards(paths, field, target);
        }
        finally
        {
            _moving = false;
        }
    }
}
