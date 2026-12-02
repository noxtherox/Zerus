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
/// a card to another column (or "Move to" in its menu) rewrites that
/// property through <see cref="CollectionBoard.PrepareMove"/>, saved with
/// history; Undo restores the previous value. The arrows in a column header
/// reorder the columns, stored in the folder's view.
/// </summary>
internal sealed partial class CollectionBoardView : UserControl
{
    private const string DragPrefix = "zerus-board-card:";
    private readonly CollectionData _data;
    private readonly PropertyDefinition? _field;
    private readonly List<CollectionGroup> _columns = [];
    private string? _dragging;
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
            if (_dragging is { } path && !_moving && CollectionBoard.Accepts(_data.Notes, _columns, _field!, path, column.Value))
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
            if (_dragging is { } path)
            {
                _dragging = null;
                await MoveAsync(path, column.Value);
            }
        };
        return frame;
    }

    /// <summary>A draggable card. Clicking opens the note; the ⋯ menu opens it
    /// or moves it to another column without dragging.</summary>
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
            _dragging = note.Path;
            args.Data.SetText(DragPrefix + note.Path);
            args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        card.DropCompleted += (_, _) => _dragging = null;
        card.Tapped += (_, _) => _data.Open(note.Path);
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open note" };
        open.Click += (_, _) => _data.Open(note.Path);
        menu.Items.Add(open);
        var move = new MenuFlyoutSubItem { Text = "Move to column" };
        foreach (var column in _columns)
        {
            var target = column.Value;
            var item = new MenuFlyoutItem { Text = Title(target), IsEnabled = CollectionBoard.Accepts(_data.Notes, _columns, _field!, note.Path, target) };
            item.Click += async (_, _) => await MoveAsync(note.Path, target);
            move.Items.Add(item);
        }
        menu.Items.Add(move);
        var more = CollectionCards.IconButton("", "Actions for " + note.Title, () => { });
        more.Flyout = menu;
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Top;
        more.Margin = new Thickness(0, 6, 6, 0);
        card.ContextFlyout = menu;
        var grid = new Grid();
        grid.Children.Add(card);
        grid.Children.Add(more);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, note.Title);
        return grid;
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

    /// <summary><c>moveBoardCard</c>: plans the property change, writes it at
    /// the note's read revision, and offers Undo.</summary>
    private async Task MoveAsync(string path, string? target)
    {
        if (_moving || _field is not { } field) return;
        _moving = true;
        try
        {
            var move = CollectionBoard.PrepareMove(_data.Notes, _data.Vault, _data.Schema, field, _columns, path, target);
            var title = _data.Notes.FirstOrDefault(note => note.Path == path)?.Title ?? path;
            var data = _data;
            await data.Write(move.Path, move.Revision, move.After);
            data.Report(InfoBarSeverity.Success, $"Moved “{title}” to {Title(target)}.", async () =>
            {
                var current = Vault.ReadNote(data.Root, move.Path);
                await data.Write(move.Path, current.Revision, move.Undo(current.Content));
            });
        }
        catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
        {
            _data.Report(InfoBarSeverity.Error, error is EditException ? "The note changed on disk. Drag it again." : error.Message, null);
        }
        finally
        {
            _moving = false;
        }
    }
}
