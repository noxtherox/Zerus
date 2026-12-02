using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Tasks;

namespace Zerus.App;

/// <summary>
/// The Tasks view (macOS MacTasksView) over <c>.zerus/tasks.json</c>:
/// All / Today / Completed, list, sort and search filters, completion
/// checkboxes, and a task editor (title, due date, priority, list,
/// category, delete). Shared with Mac and iPhone.
/// </summary>
internal sealed partial class TasksView : UserControl
{
    private readonly string _root;
    private readonly Func<IReadOnlyList<ScannedNote>> _notes;
    private readonly Action<string> _openNote;
    private readonly StackPanel _rows = new() { Spacing = 2 };
    private readonly RadioButtons _view = new() { MaxColumns = 3 };
    private readonly ComboBox _list = new() { MinWidth = 160 };
    private readonly ComboBox _sort = new() { MinWidth = 160 };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search tasks", QueryIcon = new SymbolIcon(Symbol.Find), MinWidth = 200 };
    private readonly TextBlock _status = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
    private TaskData? _data;
    private bool _building;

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
        _view.SelectionChanged += (_, _) => Render();
        _sort.SelectionChanged += (_, _) => Render();
        _list.SelectionChanged += (_, _) => { if (!_building) Render(); };
        _search.TextChanged += (_, _) => Render();

        var add = new Button { Content = "New Task", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        add.Click += async (_, _) => await EditAsync(null);
        var lists = new Button { Content = "Lists & categories…" };
        lists.Click += async (_, _) => await ManageListsAsync();

        var header = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "Tasks", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(lists);
        buttons.Children.Add(add);
        InitializeExtras(buttons);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        filters.Children.Add(_view);
        filters.Children.Add(_list);
        filters.Children.Add(_sort);
        filters.Children.Add(_search);
        Grid.SetRow(filters, 1);
        Grid.SetColumnSpan(filters, 2);
        header.Children.Add(filters);

        var layout = new Grid { Padding = new Thickness(24, 16, 24, 0), RowSpacing = 12 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(header);
        Grid.SetRow(_status, 1);
        layout.Children.Add(_status);
        var scroller = new ScrollViewer { Content = _rows, Padding = new Thickness(0, 0, 0, 24) };
        Grid.SetRow(scroller, 2);
        layout.Children.Add(scroller);
        Content = layout;
        Reload();
    }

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
            return;
        }
        _building = true;
        var selected = (_list.SelectedItem as ComboBoxItem)?.Tag as string;
        _list.Items.Clear();
        _list.Items.Add(new ComboBoxItem { Content = "All lists", Tag = "*" });
        _list.Items.Add(new ComboBoxItem { Content = _data.GeneralName, Tag = string.Empty });
        foreach (var list in _data.Lists)
        {
            _list.Items.Add(new ComboBoxItem { Content = list.Name, Tag = list.Id });
        }
        _list.SelectedItem = _list.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected) ?? _list.Items[0];
        _building = false;
        Render();
    }

    private void Render()
    {
        if (_data is not { } data) return;
        var listTag = (_list.SelectedItem as ComboBoxItem)?.Tag as string;
        var query = new TaskQuery
        {
            View = (_view.SelectedItem as RadioButton)?.Tag is TaskView view ? view : TaskView.All,
            Sort = (_sort.SelectedItem as ComboBoxItem)?.Tag is TaskSort sort ? sort : TaskSort.Created,
            List = listTag is null or "*" ? null : listTag,
            Search = _search.Text,
        };
        var results = query.Results(data.Tasks, culture: CultureInfo.CurrentCulture);
        _status.Text = (data.Warning is { } warning ? warning + "\n" : string.Empty)
            + (results.Count == 1 ? "1 task" : string.Create(CultureInfo.CurrentCulture, $"{results.Count} tasks"));
        _rows.Children.Clear();
        foreach (var task in results)
        {
            _rows.Children.Add(Row(task, data));
        }
    }

    private Grid Row(VaultTask task, TaskData data)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var check = new CheckBox { IsChecked = task.Completed, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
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
            Text = task.Title.Length == 0 ? "Untitled task" : task.Title,
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = task.Completed ? Windows.UI.Text.TextDecorations.Strikethrough : Windows.UI.Text.TextDecorations.None,
            Opacity = task.Completed ? 0.6 : 1,
        });
        var meta = new List<string>();
        if (task.Date.Length > 0) meta.Add("Scheduled " + DateDisplay.Display(task.Date));
        if (task.DueDate.Length > 0) meta.Add("Due " + DateDisplay.Display(task.DueDate));
        if (task.Completed && task.CompletedAt is { } completed) meta.Add("Completed " + DateDisplay.Day(completed));
        if (task.Priority is { Length: > 0 } priority && priority != "none") meta.Add(CultureInfo.CurrentCulture.TextInfo.ToTitleCase(priority) + " priority");
        meta.Add(TaskViews.ListName(data, task.ListId));
        if (task.Category.Length > 0) meta.Add(task.Category);
        if (task.LinkedNoteIds.Count > 0) meta.Add(task.LinkedNoteIds.Count == 1 ? "1 note" : $"{task.LinkedNoteIds.Count} notes");
        text.Children.Add(new TextBlock { Text = string.Join(" · ", meta), FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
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
            Reload();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _status.Text = error.Message;
            Reload();
            return false;
        }
    }

    /// <summary>The task editor sheet (MacTasksView): title, due date,
    /// priority, list, category, supporting notes, delete.</summary>
    private async Task EditAsync(VaultTask? existing, TaskDraft? recovered = null)
    {
        if (_data is not { } data) return;
        var task = existing?.Clone() ?? VaultTask.Create(listId: (_list.SelectedItem as ComboBoxItem)?.Tag is string id && id != "*" ? id : string.Empty);
        // Unsaved edits are kept as a private draft on this PC (TasksView.Extras.cs).
        var session = DraftSession(task, existing, recovered);
        task = session.Task;
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        var title = new TextBox { Header = "Title", Text = task.Title };
        panel.Children.Add(title);
        var due = new CalendarDatePicker { Header = "Due date", PlaceholderText = "None", DateFormat = DateDisplay.PickerFormat };
        if (VaultTask.IsValidDay(task.DueDate))
        {
            due.Date = new DateTimeOffset(DateTime.ParseExact(task.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        panel.Children.Add(due);
        var priority = new ComboBox { Header = "Priority", MinWidth = 160 };
        foreach (var value in VaultTask.Priorities)
        {
            priority.Items.Add(new ComboBoxItem { Content = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value), Tag = value });
        }
        priority.SelectedItem = priority.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == task.Priority) ?? priority.Items[0];
        panel.Children.Add(priority);
        var list = new ComboBox { Header = "List", MinWidth = 200 };
        list.Items.Add(new ComboBoxItem { Content = data.GeneralName, Tag = string.Empty });
        foreach (var entry in data.Lists) list.Items.Add(new ComboBoxItem { Content = entry.Name, Tag = entry.Id });
        list.SelectedItem = list.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == task.ListId) ?? list.Items[0];
        panel.Children.Add(list);
        var category = new ComboBox { Header = "Category", MinWidth = 200, IsEditable = true, Text = task.Category };
        foreach (var name in data.Categories) category.Items.Add(name);
        panel.Children.Add(category);
        var supporting = SupportingNotes(panel, task, _notes());
        var issue = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = existing is null ? "New task" : "Edit task",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Save",
            SecondaryButtonText = existing is null ? string.Empty : "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ActualTheme,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (title.Text.Trim().Length == 0)
            {
                issue.Text = "Enter a title.";
                args.Cancel = true;
            }
        };
        if (session.Recovered) issue.Text = "Recovered from a draft on this PC. Save to update your vault.";
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary && existing is not null)
        {
            if (await ApplyAsync(new TaskChange.Save(task, Delete: true))) session.Discard();
            UpdateDraftsButton();
            return;
        }
        void Fill(VaultTask edited)
        {
            edited.Title = title.Text.Trim();
            edited.DueDate = due.Date is { } date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
            edited.Priority = (priority.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
            edited.ListId = (list.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            edited.Category = (category.Text ?? string.Empty).Trim();
            if (!edited.LinkedNoteIds.SequenceEqual(supporting(), StringComparer.Ordinal)) edited.LinkedNoteIds = supporting();
        }
        if (result != ContentDialogResult.Primary)
        {
            KeepDraft(session, Fill);
            return;
        }
        Fill(task);
        if (await ApplyAsync(new TaskChange.Save(task))) session.Committed(task);
        else KeepDraft(session, Fill);
        UpdateDraftsButton();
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
        void AddRow(string name, TaskList? list)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new TextBox { Text = name };
            row.Children.Add(box);
            var rename = new Button { Content = "Rename" };
            Grid.SetColumn(rename, 1);
            rename.Click += async (_, _) =>
            {
                dialog.Hide();
                await ApplyAsync(new TaskChange.RenameList(list, name, box.Text.Trim()));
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
