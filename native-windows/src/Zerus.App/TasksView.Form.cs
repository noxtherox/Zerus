using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.Core;
using Zerus.Core.Tasks;

namespace Zerus.App;

/// <summary>
/// The task form (macOS MacTaskForm): title, Completed, priority, list,
/// category, Scheduled and due dates, supporting notes; Export draft…,
/// Discard draft…, Reload…, Save as new… and a confirmed Delete…. Edits
/// stay in a private draft on this PC until they are saved or discarded.
/// </summary>
internal sealed partial class TasksView
{
    private enum FormAction { None, Discard, Reload, Copy }

    /// <summary>Opens the form; confirmations close it and reopen it with the
    /// same draft when they are cancelled (one dialog at a time).</summary>
    private async Task EditAsync(VaultTask? existing, TaskDraft? recovered = null)
    {
        if (_data is null) return;
        var task = existing?.Clone() ?? VaultTask.Create(listId: _listFilter ?? string.Empty);
        // Unsaved edits are kept as a private draft on this PC (TasksView.Extras.cs).
        var session = DraftSession(task, existing, recovered);
        string? notice = null;
        while (true)
        {
            var (reopen, next) = await ShowFormAsync(session, notice);
            if (!reopen) break;
            notice = next;
        }
        UpdateDraftsButton();
    }

    private async Task<(bool Reopen, string? Notice)> ShowFormAsync(TaskDraftSession session, string? notice)
    {
        if (_data is not { } data) return (false, null);
        var task = session.Task;
        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        var title = new TextBox { Header = "Title", Text = task.Title };
        panel.Children.Add(title);
        var completed = new CheckBox { Content = "Completed", IsChecked = task.Completed };
        panel.Children.Add(completed);
        var priority = new ComboBox { Header = "Priority", MinWidth = 160 };
        foreach (var value in VaultTask.Priorities)
        {
            priority.Items.Add(new ComboBoxItem { Content = Capitalized(value), Tag = value });
        }
        if (!VaultTask.Priorities.Contains(task.Priority)) priority.Items.Add(new ComboBoxItem { Content = "Unavailable priority", Tag = task.Priority });
        priority.SelectedItem = priority.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == task.Priority) ?? priority.Items[0];
        panel.Children.Add(priority);
        var list = new ComboBox { Header = "List", MinWidth = 200 };
        list.Items.Add(new ComboBoxItem { Content = data.GeneralName, Tag = string.Empty });
        foreach (var entry in data.Lists) list.Items.Add(new ComboBoxItem { Content = entry.Name, Tag = entry.Id });
        if (task.ListId.Length > 0 && data.Lists.All(entry => entry.Id != task.ListId)) list.Items.Add(new ComboBoxItem { Content = "Unavailable list", Tag = task.ListId });
        list.SelectedItem = list.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == task.ListId) ?? list.Items[0];
        panel.Children.Add(list);
        // The vault's fixed categories (MacTasksView picker): None, each category
        // from Lists & categories…, and the task's own category marked
        // "(unavailable)" when it is no longer in the list.
        var category = new ComboBox { Header = "Category", MinWidth = 200 };
        AutomationProperties.SetName(category, "Category");
        category.Items.Add(new ComboBoxItem { Content = "None", Tag = string.Empty });
        foreach (var name in data.Categories) category.Items.Add(new ComboBoxItem { Content = name, Tag = name });
        var known = data.Categories.FirstOrDefault(name => string.Equals(name, task.Category, StringComparison.OrdinalIgnoreCase));
        if (known is null && task.Category.Length > 0) category.Items.Add(new ComboBoxItem { Content = task.Category + " (unavailable)", Tag = task.Category });
        var current = known ?? task.Category;
        category.SelectedItem = category.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == current) ?? category.Items[0];
        panel.Children.Add(category);
        var scheduled = new CalendarDatePicker { Header = "Scheduled", DateFormat = Models.DateDisplay.PickerFormat };
        if (VaultTask.IsValidDay(task.Date)) scheduled.Date = Day(task.Date);
        AutomationProperties.SetName(scheduled, "Scheduled");
        panel.Children.Add(scheduled);
        var due = new CalendarDatePicker { Header = "Due date", PlaceholderText = "None", DateFormat = Models.DateDisplay.PickerFormat };
        if (VaultTask.IsValidDay(task.DueDate)) due.Date = Day(task.DueDate);
        AutomationProperties.SetName(due, "Due date");
        panel.Children.Add(due);
        var supporting = SupportingNotes(panel, task, _notes());

        var draftRow = new Grid { ColumnSpacing = 8 };
        draftRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        draftRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var draftLabel = new TextBlock
        {
            Text = session.Recovered ? "Recovered task draft" : session.Record is not null ? "Draft kept on this PC" : "Changes are kept privately",
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        draftRow.Children.Add(draftLabel);
        var export = new Button { Content = "Export draft…" };
        Grid.SetColumn(export, 1);
        draftRow.Children.Add(export);
        panel.Children.Add(draftRow);
        var warning = new TextBlock { Text = session.Issue ?? string.Empty, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCautionBrush") };
        warning.Visibility = warning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(warning);
        var draftButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var discard = new Button { Content = "Discard draft…" };
        draftButtons.Children.Add(discard);
        var reload = new Button { Content = "Reload…", Visibility = task.IsNew ? Visibility.Collapsed : Visibility.Visible };
        draftButtons.Children.Add(reload);
        var copy = new Button { Content = "Save as new…" };
        draftButtons.Children.Add(copy);
        panel.Children.Add(draftButtons);
        var issue = new TextBlock { Text = notice ?? string.Empty, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(issue);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = task.IsNew ? "New task" : "Edit task",
            Content = new ScrollViewer { Content = panel, MaxHeight = 600 },
            PrimaryButtonText = "Save",
            SecondaryButtonText = task.IsNew ? string.Empty : "Delete…",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ActualTheme,
        };

        void Fill(VaultTask edited)
        {
            // Like the Mac form's bindings, a field is written only when its value
            // changed, so an untouched form never becomes a draft.
            var newTitle = title.Text.Trim();
            if (edited.Title != newTitle) edited.Title = newTitle;
            var done = completed.IsChecked == true;
            if (edited.Completed != done) edited.SetCompleted(done, DateTimeOffset.UtcNow);
            var newPriority = (priority.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
            if (edited.Priority != newPriority) edited.Priority = newPriority;
            var newList = (list.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            if (edited.ListId != newList) edited.ListId = newList;
            var newCategory = (category.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            if (!string.Equals(edited.Category, newCategory, StringComparison.OrdinalIgnoreCase)) edited.Category = newCategory;
            // The scheduled day defaults to the creation day; store it only when changed.
            if (scheduled.Date is { } day && DayText(day) != edited.Date) edited.Date = DayText(day);
            var newDue = due.Date is { } dueDay ? DayText(dueDay) : string.Empty;
            if (edited.DueDate != newDue) edited.DueDate = newDue;
            if (!edited.LinkedNoteIds.SequenceEqual(supporting(), StringComparer.Ordinal)) edited.LinkedNoteIds = supporting();
        }
        string? Invalid() =>
            title.Text.Trim().Length == 0 ? "Enter a title."
            : scheduled.Date is null ? "Correct the task dates before saving."
            : null;

        var action = FormAction.None;
        discard.Click += (_, _) => { action = FormAction.Discard; dialog.Hide(); };
        reload.Click += (_, _) => { action = FormAction.Reload; dialog.Hide(); };
        copy.Click += (_, _) =>
        {
            if (Invalid() is { } problem)
            {
                issue.Text = problem;
                return;
            }
            action = FormAction.Copy;
            dialog.Hide();
        };
        export.Click += async (_, _) =>
        {
            try
            {
                session.Edit(Fill);
                if (XamlRoot?.ContentIslandEnvironment is not { } environment) return;
                if (await LinkUi.PickSaveFileAsync(environment.AppWindowId, "Task draft.json", "JSON", ".json") is not { } path) return;
                var text = session.Task.ShareDraft();
                await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(false));
                draftLabel.Text = session.Record is not null ? "Draft kept on this PC" : draftLabel.Text;
                issue.Text = string.Empty;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                issue.Text = error.Message;
            }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (Invalid() is { } problem)
            {
                issue.Text = problem;
                args.Cancel = true;
            }
        };

        var result = await dialog.ShowAsync();
        // Whatever happens next, the form's values are kept in the draft first.
        session.Edit(Fill);
        if (result == ContentDialogResult.Primary)
        {
            return await CommitAsync(session, copy: false) ? (false, null) : (true, _lastIssue ?? "The task could not be saved. Your draft remains open.");
        }
        if (result == ContentDialogResult.Secondary)
        {
            var name = session.Task.Title.Length == 0 ? "Untitled task" : session.Task.Title;
            if (!await ConfirmAsync($"Delete “{name}”?", null, "Delete task")) return (true, null);
            if (!await ApplyAsync(new TaskChange.Save(session.Task, Delete: true))) return (true, _lastIssue);
            try
            {
                session.Discard();
            }
            catch (NoteOperationException error)
            {
                _lastIssue = error.Message;
                Render();
            }
            return (false, null);
        }
        switch (action)
        {
            case FormAction.Discard:
                if (!await ConfirmAsync("Discard this task draft?", "The task in your vault stays unchanged. This private draft will be removed.", "Discard draft")) return (true, null);
                try
                {
                    session.Discard();
                    return (false, null);
                }
                catch (NoteOperationException error)
                {
                    return (true, error.Message);
                }
            case FormAction.Reload:
                if (!await ConfirmAsync("Discard draft and reload?", "The latest saved task will replace this private draft.", "Discard draft and reload")) return (true, null);
                try
                {
                    var root = _root;
                    var latest = await Task.Run(() => TaskStore.Load(root));
                    if (latest.Tasks.FirstOrDefault(candidate => candidate.Id == session.Task.Id) is not { } saved)
                    {
                        throw new NoteOperationException("This task is no longer in the vault. Export its draft or save it as a new task.");
                    }
                    session.Discard();
                    session.Committed(saved);
                    Reload();
                    return (true, null);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
                {
                    return (true, error.Message);
                }
            case FormAction.Copy:
                if (!await ConfirmAsync("Save this draft as a new task?", "The original task stays unchanged. A separate task will contain this draft’s values.", "Save new task")) return (true, null);
                return await CommitAsync(session, copy: true) ? (false, null) : (true, _lastIssue ?? "The task could not be saved. Your draft remains open.");
            default:
                // Close keeps the draft (MacTaskForm onDisappear: session.keep()).
                if (session.Issue is { } kept)
                {
                    _lastIssue = kept;
                    Render();
                }
                return (false, null);
        }
    }

    /// <summary><c>commitTaskDraft</c>: saves the form's task, or a separate
    /// copy under an identity staged in the draft first.</summary>
    private async Task<bool> CommitAsync(TaskDraftSession session, bool copy)
    {
        if (_data is not { } data) return false;
        if (copy && session.CompletedCopy(data.Tasks) is { } already)
        {
            session.Committed(already);
            return true;
        }
        VaultTask task;
        try
        {
            task = copy ? session.CopyIntent() : session.Task;
        }
        catch (NoteOperationException error)
        {
            _lastIssue = error.Message;
            return false;
        }
        if (!await ApplyAsync(new TaskChange.Save(task))) return false;
        session.Committed(_data?.Tasks.FirstOrDefault(candidate => candidate.Id == task.Id) ?? task);
        return true;
    }

    private async Task<bool> ConfirmAsync(string title, string? message, string action)
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ActualTheme,
        };
        return await confirm.ShowAsync() == ContentDialogResult.Primary;
    }

    private static DateTimeOffset Day(string value) =>
        new(DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static string DayText(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
