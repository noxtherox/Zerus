using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>
/// The Table layout (<c>MacCollectionBody.table</c>): a selection check,
/// Name, Folder (when the rows come from several folders), the visible
/// properties as typed columns and Modified. Name and Modified headers
/// toggle the sort; clicking a name opens its note (or toggles it while
/// selecting); clicking a property cell edits that property
/// (<c>editCell</c>: the property sheet, or the relation picker).
/// </summary>
internal sealed partial class CollectionTableView : UserControl
{
    private const double CheckWidth = 34, NameWidth = 280, FolderWidth = 150, FieldWidth = 170, ModifiedWidth = 96;
    private const int Page = 300;
    private readonly CollectionData _data;
    private readonly List<PropertyDefinition> _fields;
    private readonly bool _showsFolder;
    private readonly StackPanel _rows = new();
    private int _shown;

    public CollectionTableView(CollectionData data)
    {
        _data = data;
        _fields = CollectionValues.VisibleFields(data.Fields, data.Controller.Layout);
        _showsFolder = data.Notes.Select(note => note.Folder).Distinct(StringComparer.Ordinal).Skip(1).Any();
        var table = new StackPanel();
        table.Children.Add(Header());
        table.Children.Add(_rows);
        var frame = new Border
        {
            Child = table,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16),
        };
        Content = new ScrollViewer
        {
            Content = frame,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        ShowMore();
    }

    private IEnumerable<double> Widths()
    {
        yield return CheckWidth;
        yield return NameWidth;
        if (_showsFolder) yield return FolderWidth;
        foreach (var _ in _fields) yield return FieldWidth;
        yield return ModifiedWidth;
    }

    private Grid Row()
    {
        var grid = new Grid { BorderBrush = Brush("DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
        foreach (var width in Widths())
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        }
        return grid;
    }

    private static void Place(Grid grid, FrameworkElement element, int column, bool divider = true)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
        if (divider && column > 0)
        {
            var line = new Border { Width = 1, Background = Brush("DividerStrokeColorDefaultBrush"), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetColumn(line, column);
            grid.Children.Add(line);
        }
    }

    private Grid Header()
    {
        var grid = Row();
        grid.Background = Brush("SubtleFillColorSecondaryBrush");
        var sort = _data.Controller.Filters.Sort;
        var column = 0;
        Place(grid, SelectAllButton(), column++);
        Place(grid, SortHeader("Name", sort == NoteSort.TitleAscending ? "" : sort == NoteSort.TitleDescending ? "" : null,
            sort == NoteSort.TitleAscending ? NoteSort.TitleDescending : NoteSort.TitleAscending), column++);
        if (_showsFolder) Place(grid, HeaderLabel("Folder"), column++);
        foreach (var field in _fields) Place(grid, HeaderLabel(field.Name), column++);
        Place(grid, SortHeader("Modified", sort == NoteSort.UpdatedDescending ? "" : sort == NoteSort.UpdatedAscending ? "" : null,
            sort == NoteSort.UpdatedDescending ? NoteSort.UpdatedAscending : NoteSort.UpdatedDescending), column);
        return grid;
    }

    /// <summary>Select all / Deselect all (the header check).</summary>
    private Button SelectAllButton()
    {
        var icon = new FontIcon { FontSize = 14 };
        var button = new Button
        {
            Content = icon,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        void Update(IReadOnlySet<string> selected)
        {
            var all = _data.Notes.Count > 0 && _data.Notes.All(note => selected.Contains(note.Path));
            var some = _data.Notes.Any(note => selected.Contains(note.Path));
            icon.Glyph = all ? CheckedGlyph : some ? "\uE73C" : UncheckedGlyph;
            icon.Foreground = some ? Brush("AccentTextFillColorPrimaryBrush") : Brush("TextFillColorSecondaryBrush");
            button.Tag = all;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, all ? "Deselect all notes" : "Select all notes");
            ToolTipService.SetToolTip(button, all ? "Deselect all" : "Select all");
        }
        Update(_data.Selected());
        _data.Watch(Update);
        button.Click += (_, _) => _data.SelectAll(button.Tag is not true);
        return button;
    }

    private const string CheckedGlyph = "\uE73A", UncheckedGlyph = "\uE739";

    private static TextBlock HeaderLabel(string text)
    {
        var label = CollectionCards.Text(text, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        label.Margin = new Thickness(10, 8, 10, 8);
        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return label;
    }

    private Button SortHeader(string title, string? arrow, NoteSort next)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var label = CollectionCards.Text(title, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        content.Children.Add(label);
        if (arrow is not null) content.Children.Add(new FontIcon { Glyph = arrow, FontSize = 9 });
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Sort by " + title.ToLower(CultureInfo.CurrentCulture));
        ToolTipService.SetToolTip(button, "Sort by " + title.ToLower(CultureInfo.CurrentCulture));
        button.Click += (_, _) =>
        {
            var filters = _data.Controller.Filters.Clone();
            filters.Sort = next;
            _data.Controller.SetFilters(filters);
        };
        return button;
    }

    private void ShowMore()
    {
        if (_rows.Children.LastOrDefault() is Button { Tag: "more" } more)
        {
            _rows.Children.Remove(more);
        }
        if (_data.Notes.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = "No notes match this view", Margin = new Thickness(28), Foreground = Brush("TextFillColorSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Center });
            return;
        }
        foreach (var note in _data.Notes.Skip(_shown).Take(Page))
        {
            _rows.Children.Add(NoteRow(note));
        }
        _shown = Math.Min(_data.Notes.Count, _shown + Page);
        if (_shown < _data.Notes.Count)
        {
            var button = new Button
            {
                Tag = "more",
                Content = string.Create(CultureInfo.CurrentCulture, $"Show more ({_data.Notes.Count - _shown} more)"),
                Margin = new Thickness(10),
            };
            button.Click += (_, _) => ShowMore();
            _rows.Children.Add(button);
        }
    }

    private Grid NoteRow(ScannedNote note)
    {
        var grid = Row();
        grid.Tag = "row";
        var column = 0;
        var selected = _data.Selected().Contains(note.Path);
        var checkIcon = new FontIcon { Glyph = selected ? CheckedGlyph : UncheckedGlyph, FontSize = 14 };
        var check = new Button
        {
            Content = checkIcon,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 10, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, (selected ? "Deselect " : "Select ") + note.Title);
        check.Click += (_, _) => _data.Toggle(note.Path);
        _data.Watch(set =>
        {
            var on = set.Contains(note.Path);
            checkIcon.Glyph = on ? CheckedGlyph : UncheckedGlyph;
            checkIcon.Foreground = on ? Brush("AccentTextFillColorPrimaryBrush") : Brush("TextFillColorTertiaryBrush");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, (on ? "Deselect " : "Select ") + note.Title);
        });
        checkIcon.Foreground = selected ? Brush("AccentTextFillColorPrimaryBrush") : Brush("TextFillColorTertiaryBrush");
        Place(grid, check, column++);

        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (note.Pinned) name.Children.Add(new FontIcon { Glyph = FolderItem.PinGlyph, FontSize = 10, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
        var title = CollectionCards.Text(note.Title, "BodyStrongTextBlockStyle", lines: 2);
        title.MaxWidth = NameWidth - 40;
        name.Children.Add(title);
        var open = CellButton(name, note.Title);
        open.Click += (_, _) => _data.Activate(note.Path);
        Place(grid, open, column++);
        if (_showsFolder)
        {
            Place(grid, Cell(CollectionCards.Text(note.Folder.Length == 0 ? "Vault root" : note.Folder, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush")), column++);
        }
        foreach (var field in _fields)
        {
            var edit = CellButton(Value(CollectionValues.Cell(note, field, CollectionCards.DateFormat, _data.Vault)), "Edit " + field.Name + " for " + note.Title);
            edit.IsEnabled = !note.Path.StartsWith(".trash/", StringComparison.Ordinal);
            ToolTipService.SetToolTip(edit, "Edit " + field.Name + " for " + note.Title);
            edit.Click += async (_, _) => await _data.EditCell(note.Path, field);
            Place(grid, edit, column++);
        }
        var modified = DateTimeOffset.FromUnixTimeMilliseconds(note.UpdatedAtMs).ToLocalTime();
        var date = CollectionCards.Text(DateDisplay.Day(modified), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        date.HorizontalAlignment = HorizontalAlignment.Right;
        Place(grid, Cell(date), column);
        CollectionCards.Restyle(grid, selected);
        _data.Mark(note.Path, grid);
        CollectionCards.AttachNoteMenu(grid, _data, note);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, note.Title);
        return grid;
    }

    /// <summary>A borderless button filling its cell (MacBoxButtonStyle).</summary>
    private static Button CellButton(FrameworkElement content, string name)
    {
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(10, 9, 10, 9),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    private static Border Cell(FrameworkElement content) => new() { Child = content, Padding = new Thickness(10, 9, 10, 9) };

    private static FrameworkElement Value(TableCell cell)
    {
        switch (cell.Kind)
        {
            case TableCellKind.Empty:
                return CollectionCards.Text("No value", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            case TableCellKind.Checkbox:
                var box = new FontIcon
                {
                    Glyph = cell.Checked ? "" : "",
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Foreground = cell.Checked ? Brush("AccentTextFillColorPrimaryBrush") : Brush("TextFillColorSecondaryBrush"),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, cell.Text);
                return box;
            case TableCellKind.Chips:
                var chips = new StackPanel { Spacing = 4 };
                foreach (var label in cell.Chips)
                {
                    chips.Children.Add(new Border
                    {
                        Child = CollectionCards.Text(label, "CaptionTextBlockStyle"),
                        Padding = new Thickness(7, 2, 7, 2),
                        CornerRadius = new CornerRadius(5),
                        Background = Brush("SubtleFillColorSecondaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Left,
                    });
                }
                if (cell.More > 0)
                {
                    chips.Children.Add(CollectionCards.Text(string.Create(CultureInfo.CurrentCulture, $"+{cell.More} more"), "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
                }
                return chips;
            default:
                return CollectionCards.Text(cell.Text, "BodyTextBlockStyle", lines: 3);
        }
    }
}
