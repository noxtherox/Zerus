using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Collections;
using static Zerus.App.Editor.BlockRow;

namespace Zerus.App.Collections;

/// <summary>
/// A folder's Table, Gallery, Kanban or Calendar layout, shown instead of
/// the note list and editor (<c>MacCollectionViews</c>). The header holds
/// the layout, Group by / Date property and Properties controls
/// (<c>MacCollectionBody.controls</c>), Select, filters and saved views; the
/// window's bulk bar floats over the layout while notes are selected
/// (<c>floatingBulkBar</c>).
/// </summary>
internal sealed partial class CollectionView : UserControl
{
    private readonly TextBlock _title = CollectionCards.Text(string.Empty, "SubtitleTextBlockStyle");
    private readonly TextBlock _count = CollectionCards.Text(string.Empty, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly StackPanel _controls = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly AutoSuggestBox _search = new()
    {
        PlaceholderText = "Search notes",
        QueryIcon = new SymbolIcon(Symbol.Find),
        Width = 240,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly InfoBar _message = new() { IsOpen = false, Margin = new Thickness(16, 0, 16, 0) };
    private readonly ContentControl _body = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
        IsTabStop = false,
    };
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FrameworkElement>> _marks = new(StringComparer.Ordinal);
    private readonly List<Action<IReadOnlySet<string>>> _watchers = [];
    private DateOnly _month = CollectionCalendarView.First(DateOnly.FromDateTime(DateTime.Today));
    private string? _scopeKey;
    private CollectionData? _data;

    public CollectionView()
    {
        var header = new Grid { Padding = new Thickness(20, 12, 16, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // The collection's quick filter, as in the Mac's wide collection header.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search this collection");
        _search.TextChanged += (sender, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) QueryTyped?.Invoke(this, (sender.Text, false));
        };
        _search.QuerySubmitted += (sender, _) => QueryTyped?.Invoke(this, (sender.Text, true));
        Grid.SetColumn(_search, 1);
        header.Children.Add(_search);
        var heading = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(_title);
        heading.Children.Add(_count);
        header.Children.Add(heading);
        var scroller = new ScrollViewer
        {
            Content = _controls,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(scroller, 2);
        header.Children.Add(scroller);
        var layout = new Grid
        {
            Background = Brush("LayerFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            CornerRadius = new CornerRadius(8, 0, 0, 0),
        };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(header);
        Grid.SetRow(_message, 1);
        layout.Children.Add(_message);
        Grid.SetRow(_body, 2);
        layout.Children.Add(_body);
        SetUpKeyboard();
        Grid.SetRow(BarHost, 2);
        layout.Children.Add(BarHost);
        Content = layout;
    }

    /// <summary>The layout menu chose a mode (handled by the window).</summary>
    public event EventHandler<ViewMode>? ModeChosen;

    /// <summary>Hide subtype notes in the layout menu (set by the window).</summary>
    public Func<string, bool>? SubtypesHidden { get; set; }

    /// <summary>Hide subtype notes was toggled for a folder.</summary>
    public Action<string, bool>? HideSubtypes { get; set; }

    /// <summary>Extra header controls for the collection (Empty Trash in
    /// Trash), rebuilt with the other controls; null for none.</summary>
    public Func<FrameworkElement?>? HeaderAccessory { get; set; }

    /// <summary>Select / Done was clicked (handled by the window).</summary>
    public event EventHandler? SelectClicked;

    /// <summary>The header's quick filter changed (text, Enter pressed).</summary>
    public event EventHandler<(string Text, bool Submitted)>? QueryTyped;

    /// <summary>Shows the window's query in the header's field.</summary>
    public void SetQuery(string query)
    {
        if (!string.Equals(_search.Text, query, StringComparison.Ordinal)) _search.Text = query;
    }

    /// <summary>Holds the window's bulk bar over the bottom of the layout.</summary>
    public Grid BarHost { get; } = new()
    {
        VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Center,
        MinWidth = 360,
        MaxWidth = 560,
        Margin = new Thickness(0, 0, 0, 6),
    };

    /// <summary>Restyles the rendered notes after the selection changed.</summary>
    public void MarkSelection(IReadOnlySet<string> selected, bool selecting)
    {
        foreach (var (path, controls) in _marks)
        {
            foreach (var control in controls) CollectionCards.Restyle(control, selected.Contains(path));
        }
        foreach (var watcher in _watchers) watcher(selected);
        if (_selectButton is not null)
        {
            _selectButton.Content = selecting ? "Done" : "Select";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_selectButton, selecting ? "Done selecting" : "Select notes");
        }
    }

    private Button? _selectButton;

    /// <summary>Registers an update to run when the selection changes.</summary>
    public void Watch(Action<IReadOnlySet<string>> update) => _watchers.Add(update);

    /// <summary>Registers a control showing a note's selected state (<see cref="CollectionData.Mark"/>).</summary>
    public void Mark(string path, FrameworkElement control)
    {
        if (!_marks.TryGetValue(path, out var controls)) _marks[path] = controls = [];
        controls.Add(control);
    }

    /// <summary>Shows the collection's current layout.</summary>
    public void Render(CollectionData data, string title, Func<IReadOnlyList<ScannedNote>> scope)
    {
        var scopeKey = data.Root + "\n" + data.Controller.Key;
        if (scopeKey != _scopeKey)
        {
            _scopeKey = scopeKey;
            _collapsedGroups.Clear();
            _message.IsOpen = false;
        }
        _data = data;
        _title.Text = title;
        _count.Text = data.Notes.Count == 1 ? "1 note" : string.Create(CultureInfo.CurrentCulture, $"{data.Notes.Count} notes");
        BuildControls(data, scope);
        _marks.Clear();
        _watchers.Clear();
        _body.Content = data.Controller.Mode switch
        {
            ViewMode.Table => new CollectionTableView(data),
            ViewMode.Kanban => new CollectionBoardView(data),
            ViewMode.Calendar => new CollectionCalendarView(data, () => _month, month => _month = month),
            _ => new CollectionGalleryView(data, _collapsedGroups),
        };
    }

    /// <summary>Shows a message, optionally with Undo.</summary>
    public void Report(InfoBarSeverity severity, string message, Func<Task>? undo)
    {
        _message.Severity = severity;
        _message.Title = string.Empty;
        _message.Message = message;
        if (undo is null)
        {
            _message.ActionButton = null;
        }
        else
        {
            var button = new Button { Content = "Undo" };
            button.Click += async (_, _) =>
            {
                _message.IsOpen = false;
                try
                {
                    await undo();
                }
                catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
                {
                    Report(InfoBarSeverity.Error, "Couldn't undo: " + (error is EditException ? "the note changed on disk." : error.Message), null);
                }
            };
            _message.ActionButton = button;
        }
        _message.IsOpen = true;
    }

    private void BuildControls(CollectionData data, Func<IReadOnlyList<ScannedNote>> scope)
    {
        var controller = data.Controller;
        _controls.Children.Clear();
        var toolbar = new CollectionToolbar(controller, scope, compact: false);
        if (SubtypesHidden is not null && HideSubtypes is not null)
        {
            toolbar.SubtypesHidden = SubtypesHidden;
            toolbar.HideSubtypes = HideSubtypes;
            toolbar.Rebuild();
        }
        toolbar.ModeChosen += (_, mode) => ModeChosen?.Invoke(this, mode);
        var layout = controller.Layout;
        if (controller.Mode is ViewMode.Gallery or ViewMode.Kanban)
        {
            var groupable = data.Fields.Where(field => (controller.Mode == ViewMode.Gallery || field.Type != PropertyType.Relation)
                && field.Type != PropertyType.Unsupported && !(field.Type == PropertyType.List && field.Multiple)).ToList();
            var current = controller.Mode == ViewMode.Kanban ? CollectionBoard.Field(data.Fields, layout) : CollectionValues.GroupingField(data.Fields, layout, controller.Mode);
            _controls.Children.Add(Picker("Group by", "No grouping", groupable, current, name =>
            {
                var next = controller.Layout.Clone();
                next.GroupBy = name;
                controller.SetLayout(next);
            }));
        }
        if (controller.Mode == ViewMode.Calendar)
        {
            _controls.Children.Add(Picker("Date property", "Choose date", data.Fields.Where(field => field.Type == PropertyType.Date).ToList(),
                CollectionValues.CalendarField(data.Fields, layout), name =>
                {
                    var next = controller.Layout.Clone();
                    next.DateProperty = name;
                    controller.SetLayout(next);
                }));
        }
        var properties = new MenuFlyout();
        foreach (var field in data.Fields)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = field.Name,
                IsChecked = layout.VisibleProperties.Any(name => string.Equals(name, field.Name, StringComparison.OrdinalIgnoreCase)),
            };
            item.Click += (_, _) =>
            {
                var next = controller.Layout.Clone();
                next.VisibleProperties.RemoveAll(name => string.Equals(name, field.Name, StringComparison.OrdinalIgnoreCase));
                if (item.IsChecked) next.VisibleProperties.Add(field.Name);
                controller.SetLayout(next);
            };
            properties.Items.Add(item);
        }
        if (properties.Items.Count == 0)
        {
            properties.Items.Add(new MenuFlyoutItem { Text = "No properties in this folder", IsEnabled = false });
        }
        var shown = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        shown.Children.Add(new FontIcon { Glyph = "", FontSize = 13 });
        shown.Children.Add(new TextBlock { Text = "Properties", VerticalAlignment = VerticalAlignment.Center });
        var propertiesButton = new DropDownButton { Content = shown, Flyout = properties };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(propertiesButton, "Visible properties");
        _controls.Children.Add(propertiesButton);
        _controls.Children.Add(toolbar);
        // Select (MacWorkspaceView selectButton): clicks then toggle notes for bulk actions.
        _selectButton = new Button { Content = data.Selecting() ? "Done" : "Select" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_selectButton, data.Selecting() ? "Done selecting" : "Select notes");
        ToolTipService.SetToolTip(_selectButton, "Select notes for bulk actions (or Ctrl-click them)");
        _selectButton.Click += (_, _) => SelectClicked?.Invoke(this, EventArgs.Empty);
        _controls.Children.Add(_selectButton);
        if (HeaderAccessory?.Invoke() is { } extra) _controls.Children.Add(extra);
    }

    private static ComboBox Picker(string header, string none, List<PropertyDefinition> fields, PropertyDefinition? current, Action<string?> changed)
    {
        var box = new ComboBox { MinWidth = 170, PlaceholderText = header };
        box.Items.Add(new ComboBoxItem { Content = none, Tag = string.Empty });
        foreach (var field in fields)
        {
            box.Items.Add(new ComboBoxItem { Content = field.Name, Tag = field.Name });
        }
        box.SelectedIndex = current is null ? 0 : fields.FindIndex(field => field.Name == current.Name) + 1;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: string name } && name != (current?.Name ?? string.Empty))
            {
                changed(name.Length == 0 ? null : name);
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, header);
        ToolTipService.SetToolTip(box, header);
        return box;
    }
}
