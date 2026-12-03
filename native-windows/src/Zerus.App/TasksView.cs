using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Tasks;

namespace Zerus.App;

/// <summary>
/// The Tasks view (macOS MacTasksView) over <c>.zerus/tasks.json</c>: list
/// cards with pending counts, All / Today / Completed, search, sort,
/// category and priority filters, "Show older completed", completion
/// checkboxes, a collapsible Completed group and the task form
/// (TasksView.Form.cs). Shared with Mac and iPhone.
/// </summary>
internal sealed partial class TasksView : UserControl
{
    private static readonly string[] PriorityFilters = ["none", "low", "medium", "high"];

    private readonly string _root;
    private readonly Func<IReadOnlyList<ScannedNote>> _notes;
    private readonly Action<string> _openNote;
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly RadioButtons _view = new() { MaxColumns = 3 };
    private readonly ComboBox _sort = new() { MinWidth = 180 };
    private readonly ComboBox _category = new() { MinWidth = 200 };
    private readonly ComboBox _priority = new() { MinWidth = 170 };
    private readonly CheckBox _older = new() { Content = "Show older completed", MinWidth = 0 };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search tasks…", QueryIcon = new SymbolIcon(Symbol.Find), MinWidth = 200 };
    private readonly TextBlock _status = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _totals = new() { FontSize = 12, Opacity = 0.65, Margin = new Thickness(0, 6, 0, 10) };
    private TaskData? _data;
    // The list filter: null for all lists, "" for the default list (the Mac view opens on it).
    private string? _listFilter = string.Empty;
    private bool _completedOpen;
    private bool _building;
    private string? _lastIssue;

    public TasksView(string root, Func<IReadOnlyList<ScannedNote>> notes, Action<string> openNote)
    {
        _root = root;
        _notes = notes;
        _openNote = openNote;
        foreach (var view in Enum.GetValues<TaskView>())
        {
            _view.Items.Add(new RadioButton { Content = TaskQuery.Label(view), Tag = view, MinWidth = 0 });
        }
        _view.SelectedIndex = 0;
        foreach (var sort in Enum.GetValues<TaskSort>())
        {
            _sort.Items.Add(new ComboBoxItem { Content = TaskQuery.Label(sort), Tag = sort });
        }
        _sort.SelectedIndex = 0;
        AutomationProperties.SetName(_sort, "Sort");
        _priority.Items.Add(new ComboBoxItem { Content = "All priorities", Tag = string.Empty });
        foreach (var value in PriorityFilters)
        {
            _priority.Items.Add(new ComboBoxItem { Content = Capitalized(value), Tag = value });
        }
        _priority.SelectedIndex = 0;
        AutomationProperties.SetName(_priority, "Priority");
        AutomationProperties.SetName(_category, "Category");
        _view.SelectionChanged += (_, _) => Render();
        _sort.SelectionChanged += (_, _) => Render();
        _priority.SelectionChanged += (_, _) => Render();
        _category.SelectionChanged += (_, _) => { if (!_building) Render(); };
        _older.Click += (_, _) => Render();
        _search.TextChanged += (_, _) => Render();

        var add = new Button { Content = "New task", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        add.Click += async (_, _) => await EditAsync(null);
        var lists = new Button { Content = "Lists & categories…" };
        lists.Click += async (_, _) => await ManageListsAsync();

        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Tasks", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(lists);
        buttons.Children.Add(add);
        InitializeExtras(buttons);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);

        var cards = new ScrollViewer
        {
            Content = _cards,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 0, 6),
        };
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        filters.Children.Add(_view);
        filters.Children.Add(_search);
        filters.Children.Add(_sort);
        var more = new Grid { ColumnSpacing = 12 };
        more.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        more.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        more.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        more.Children.Add(_category);
        Grid.SetColumn(_priority, 1);
        more.Children.Add(_priority);
        _older.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_older, 2);
        more.Children.Add(_older);

        var top = new StackPanel { Spacing = 12 };
        top.Children.Add(header);
        top.Children.Add(cards);
        top.Children.Add(filters);
        top.Children.Add(more);
        top.Children.Add(_status);

        var layout = new Grid { Padding = new Thickness(24, 16, 24, 0), RowSpacing = 12 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(top);
        var scroller = new ScrollViewer { Content = _rows, Padding = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        Grid.SetRow(_totals, 2);
        layout.Children.Add(_totals);
        Content = layout;
        Reload();
    }

    private static string Capitalized(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>Re-reads <c>.zerus/tasks.json</c> (it may have changed on another device).</summary>
    public void Reload()
    {
        try
        {
            _data = TaskStore.Load(_root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _data = null;
            _status.Text = "Tasks are unavailable: " + error.Message;
            _rows.Children.Clear();
            _cards.Children.Clear();
            _totals.Text = string.Empty;
            return;
        }
        _building = true;
        var selected = (_category.SelectedItem as ComboBoxItem)?.Tag as string;
        _category.Items.Clear();
        _category.Items.Add(new ComboBoxItem { Content = "All categories", Tag = string.Empty });
        foreach (var name in _data.Categories)
        {
            _category.Items.Add(new ComboBoxItem { Content = name, Tag = name });
        }
        // A removed category falls back to all categories (MacTasksView onChange).
        _category.SelectedItem = _category.Items.OfType<ComboBoxItem>().FirstOrDefault(item => selected is { Length: > 0 } && string.Equals((string)item.Tag, selected, StringComparison.OrdinalIgnoreCase)) ?? _category.Items[0];
        _building = false;
        Render();
    }

    private TaskQuery Query() => new()
    {
        View = (_view.SelectedItem as RadioButton)?.Tag is TaskView view ? view : TaskView.All,
        Sort = (_sort.SelectedItem as ComboBoxItem)?.Tag is TaskSort sort ? sort : TaskSort.Created,
        List = _listFilter,
        Category = (_category.SelectedItem as ComboBoxItem)?.Tag is string { Length: > 0 } category ? category : null,
        Priority = (_priority.SelectedItem as ComboBoxItem)?.Tag is string { Length: > 0 } priority ? priority : null,
        Search = _search.Text,
        ShowOlderCompleted = _older.IsChecked == true,
    };

    private void Render()
    {
        if (_data is not { } data) return;
        var query = Query().Reconciled(data);
        _listFilter = query.List;
        RenderCards(data);
        var visible = query.Results(data.Tasks, culture: CultureInfo.CurrentCulture);
        var pending = visible.Where(task => !task.Completed).ToList();
        var completed = visible.Where(task => task.Completed).ToList();
        var notes = new List<string>();
        if (_lastIssue is { } issue) notes.Add(issue);
        if (_draftIssue is { } draftIssue) notes.Add(draftIssue);
        if (data.Warning is { } warning) notes.Add(warning);
        _status.Text = string.Join("\n", notes);
        _status.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _rows.Children.Clear();
        foreach (var task in pending)
        {
            _rows.Children.Add(Row(task, data));
        }
        if (completed.Count > 0)
        {
            var group = new StackPanel { Spacing = 2 };
            foreach (var task in completed) group.Children.Add(Row(task, data));
            var expander = new Expander
            {
                Header = new TextBlock { Text = string.Create(CultureInfo.CurrentCulture, $"Completed · {completed.Count}"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                Content = group,
                IsExpanded = query.View == TaskView.Completed || _completedOpen,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0),
            };
            AutomationProperties.SetName(expander, "Completed tasks");
            expander.Expanding += (_, _) => _completedOpen = true;
            expander.Collapsed += (_, _) => _completedOpen = false;
            _rows.Children.Add(expander);
        }
        if (visible.Count == 0)
        {
            var empty = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 48, 0, 0) };
            empty.Children.Add(new FontIcon { Glyph = "", FontSize = 32, Opacity = 0.5 });
            empty.Children.Add(new TextBlock { Text = "No tasks", HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            empty.Children.Add(new TextBlock { Text = "Try another list or filter, or add a task.", HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7 });
            _rows.Children.Add(empty);
        }
        _totals.Text = string.Create(CultureInfo.CurrentCulture, $"{pending.Count} pending · {completed.Count} completed");
    }

    /// <summary>The list cards (MacTasksView listCard): all lists, the default
    /// list and each list, with its pending tasks.</summary>
    private void RenderCards(TaskData data)
    {
        var counts = TaskViews.PendingCounts(data.Tasks);
        _cards.Children.Clear();
        void Card(string name, string? id, int pending)
        {
            var text = new StackPanel { Spacing = 4 };
            text.Children.Add(new TextBlock { Text = name, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = string.Create(CultureInfo.CurrentCulture, $"{pending} pending"), FontSize = 12, Opacity = 0.7 });
            var selected = _listFilter == id;
            var card = new Button
            {
                Content = text,
                Width = 160,
                Padding = new Thickness(13, 10, 13, 10),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(selected ? 2 : 1),
            };
            if (selected) card.BorderBrush = BlockRow.Brush("AccentFillColorDefaultBrush");
            AutomationProperties.SetName(card, name + " task list");
            AutomationProperties.SetItemStatus(card, selected ? "Selected" : string.Empty);
            card.Click += (_, _) =>
            {
                _listFilter = id;
                Render();
            };
            _cards.Children.Add(card);
        }
        Card("All lists", null, counts.Values.Sum());
        Card(data.GeneralName, string.Empty, counts.GetValueOrDefault(string.Empty));
        foreach (var list in data.Lists)
        {
            Card(list.Name, list.Id, counts.GetValueOrDefault(list.Id));
        }
    }

    private Grid Row(VaultTask task, TaskData data)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = task.Title.Length == 0 ? "Untitled task" : task.Title;
        var check = new CheckBox { IsChecked = task.Completed, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(check, (task.Completed ? "Reopen " : "Complete ") + title);
        check.Click += async (_, _) =>
        {
            var copy = task.Clone();
            copy.SetCompleted(check.IsChecked == true, DateTimeOffset.UtcNow);
            await ApplyAsync(new TaskChange.Save(copy));
        };
        row.Children.Add(check);
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = title,
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = task.Completed ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
            Opacity = task.Completed ? 0.6 : 1,
        });
        var meta = new List<string>();
        if (task.Date.Length > 0) meta.Add("Scheduled " + DateDisplay.Display(task.Date));
        if (task.DueDate.Length > 0) meta.Add("Due " + DateDisplay.Display(task.DueDate));
        if (task.Completed && task.CompletedAt is { } completed) meta.Add("Completed " + DateDisplay.Day(completed));
        meta.Add(TaskViews.ListName(data, task.ListId));
        if (task.Category.Length > 0) meta.Add(task.Category);
        if (task.LinkedNoteIds.Count > 0) meta.Add(task.LinkedNoteIds.Count == 1 ? "1 note" : $"{task.LinkedNoteIds.Count} notes");
        text.Children.Add(new TextBlock { Text = string.Join(" · ", meta), FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (task.Priority is { Length: > 0 } priority && priority != "none")
        {
            var label = new TextBlock { Text = Capitalized(priority), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = priority == "high" ? 1 : 0.65 };
            if (priority == "high") label.Foreground = BlockRow.Brush("SystemFillColorCriticalBrush");
            trailing.Children.Add(label);
        }
        var edit = new HyperlinkButton { Content = "Edit…", Padding = new Thickness(6, 2, 6, 2) };
        AutomationProperties.SetName(edit, "Edit " + title);
        edit.Click += async (_, _) => await EditAsync(task);
        trailing.Children.Add(edit);
        Grid.SetColumn(trailing, 2);
        row.Children.Add(trailing);
        row.PointerEntered += (_, _) => row.Background = BlockRow.Brush("SubtleFillColorSecondaryBrush");
        row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        text.Tapped += async (_, _) => await EditAsync(task);
        return row;
    }

    private async Task<bool> ApplyAsync(TaskChange change)
    {
        try
        {
            var root = _root;
            _data = await Task.Run(() => TaskStore.Change(root, change));
            _lastIssue = null;
            Reload();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _lastIssue = error.Message;
            Reload();
            return false;
        }
    }

    /// <summary>Lists (MacTaskCollectionsView): create, rename, delete; rename the default list.</summary>
    private async Task ManageListsAsync()
    {
        if (_data is not { } data) return;
        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Lists & categories",
            Content = panel,
            CloseButtonText = "Done",
            RequestedTheme = ActualTheme,
        };
        var counts = TaskViews.TaskCounts(data.Tasks);
        // MacTaskNameForm: a failed rename keeps the dialog open with the reason.
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        panel.Children.Add(issue);
        void AddRow(string name, TaskList? list)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new TextBox { Text = name };
            if (list is null)
            {
                row.Children.Add(box);
            }
            else
            {
                // MacTaskCollectionsView: "N tasks" under each list.
                var cell = new StackPanel { Spacing = 2 };
                cell.Children.Add(box);
                var count = counts.GetValueOrDefault(list.Id);
                cell.Children.Add(new TextBlock { Text = $"{count} tasks", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 });
                row.Children.Add(cell);
            }
            var rename = new Button { Content = "Rename" };
            Grid.SetColumn(rename, 1);
            rename.Click += async (_, _) =>
            {
                if (box.Text.Trim().Length == 0) return;
                rename.IsEnabled = false;
                if (await ApplyAsync(new TaskChange.RenameList(list, name, box.Text.Trim())))
                {
                    dialog.Hide();
                    return;
                }
                issue.Text = _lastIssue ?? "The list could not be renamed.";
                issue.Visibility = Visibility.Visible;
                _lastIssue = null;
                Reload();
                rename.IsEnabled = true;
            };
            row.Children.Add(rename);
            if (list is not null)
            {
                var delete = new Button { Content = "Delete" };
                Grid.SetColumn(delete, 2);
                delete.Click += async (_, _) =>
                {
                    dialog.Hide();
                    var (reviewTitle, detail, change) = TaskViews.DeleteListReview(data, list);
                    var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = reviewTitle, Content = detail, PrimaryButtonText = "Delete", CloseButtonText = "Cancel", RequestedTheme = ActualTheme };
                    if (await confirm.ShowAsync() == ContentDialogResult.Primary) await ApplyAsync(change);
                };
                row.Children.Add(delete);
            }
            panel.Children.Add(row);
        }
        AddRow(data.GeneralName, null);
        foreach (var list in data.Lists) AddRow(list.Name, list);
        var create = new Grid { ColumnSpacing = 6 };
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var newName = new TextBox { PlaceholderText = "New list name" };
        create.Children.Add(newName);
        var add = new Button { Content = "Add list" };
        Grid.SetColumn(add, 1);
        add.Click += async (_, _) =>
        {
            if (newName.Text.Trim().Length == 0) return;
            dialog.Hide();
            await ApplyAsync(new TaskChange.CreateList(TaskViews.NewListId(), newName.Text.Trim()));
        };
        create.Children.Add(add);
        panel.Children.Add(create);
        AddCategoryRows(panel, dialog, data);
        await dialog.ShowAsync();
    }
}
