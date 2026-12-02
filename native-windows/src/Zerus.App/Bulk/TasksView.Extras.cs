using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Bulk;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Tasks;

namespace Zerus.App;

/// <summary>
/// Task editor and collection extras (macOS MacTaskCollectionsView,
/// MacTaskDraftsView, MacTaskNotes picker): categories in Lists &amp;
/// categories, linking supporting notes from the editor, and private task
/// drafts kept on this PC when the editor closes with unsaved changes.
/// </summary>
internal sealed partial class TasksView
{
    private TaskDraftStore? _drafts;
    private string? _draftIssue;
    private readonly Button _draftsButton = new() { Content = "Drafts (0)" };

    /// <summary>This vault's draft store under the device folder (none under
    /// automation without <c>ZERUS_DEVICE_DIR</c>).</summary>
    private TaskDraftStore? Drafts()
    {
        if (_drafts is not null || DeviceStore.PathFor("TaskDrafts") is not { } folder) return _drafts;
        try
        {
            _drafts = new TaskDraftStore(folder, _root, null);
            _draftIssue = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _draftIssue = error.Message;
        }
        return _drafts;
    }

    private void InitializeExtras(StackPanel buttons)
    {
        _draftsButton.Click += async (_, _) => await ShowDraftsAsync();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_draftsButton, "Task drafts");
        buttons.Children.Insert(0, _draftsButton);
        UpdateDraftsButton();
    }

    private void UpdateDraftsButton()
    {
        var store = Drafts();
        store?.Reload();
        var count = store?.Records.Count ?? 0;
        _draftsButton.Content = $"Drafts ({count})";
        _draftsButton.Visibility = count > 0 || (store?.Unreadable.Count ?? 0) > 0 || _draftIssue is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The editor's draft session; a recovered draft reopens its values.</summary>
    private TaskDraftSession DraftSession(VaultTask task, VaultTask? canonical, TaskDraft? recovered) =>
        new(task, Drafts(), canonical, recovered, _draftIssue);

    /// <summary>Closing the editor without saving keeps its edits as a draft.</summary>
    private void KeepDraft(TaskDraftSession session, Action<VaultTask> fields)
    {
        session.Edit(fields);
        if (session.Issue is { } issue) _status.Text = issue;
        UpdateDraftsButton();
    }

    // ---- Supporting notes picker (MacTaskNotes) ----

    /// <summary>Adds the supporting-notes editor to the task sheet and
    /// returns a reader for the resulting tokens.</summary>
    private Func<IReadOnlyList<string>> SupportingNotes(StackPanel panel, VaultTask task, IReadOnlyList<ScannedNote> notes)
    {
        var tokens = task.LinkedNoteIds.ToList();
        var rows = new StackPanel { Spacing = 2 };
        var search = new AutoSuggestBox { PlaceholderText = "Link a note…", QueryIcon = new SymbolIcon(Symbol.Find) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Link a supporting note");
        var shown = new Dictionary<string, ScannedNote>(StringComparer.Ordinal);

        void Render()
        {
            rows.Children.Clear();
            foreach (var token in tokens)
            {
                var note = TaskNotes.Resolve(token, notes);
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (note is not null)
                {
                    var link = new HyperlinkButton { Content = note.Title, Padding = new Thickness(0) };
                    var path = note.Path;
                    link.Click += (_, _) => _openNote(path);
                    row.Children.Add(link);
                }
                else
                {
                    row.Children.Add(BulkUi.Caption("Missing note (" + token + ")"));
                }
                var unlink = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(6, 3, 6, 3) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(unlink, "Unlink " + (note?.Title ?? token));
                var current = token;
                unlink.Click += (_, _) =>
                {
                    tokens.Remove(current);
                    Render();
                };
                Grid.SetColumn(unlink, 1);
                row.Children.Add(unlink);
                rows.Children.Add(row);
            }
        }

        void Suggest(string query)
        {
            shown.Clear();
            foreach (var note in TaskNotes.Candidates(notes, query.Trim(), null).Where(note => !TaskNotes.IsLinked(note, tokens, notes)).Take(20))
            {
                shown.TryAdd(note.Title + " — " + note.Path, note);
            }
        }
        search.TextChanged += (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            Suggest(search.Text);
            search.ItemsSource = new BindableItems(shown.Keys);
        };
        void Link(string? label)
        {
            if (label is null || !shown.TryGetValue(label, out var note)) return;
            tokens = TaskNotes.Toggle(tokens, note, true, notes);
            search.Text = string.Empty;
            search.ItemsSource = null;
            Render();
        }
        search.SuggestionChosen += (_, args) => Link(args.SelectedItem as string);
        search.QuerySubmitted += (_, args) =>
        {
            // Submitting typed text (Enter or the search button) links the best match.
            if (args.ChosenSuggestion is null && args.QueryText.Trim().Length > 0) Suggest(args.QueryText);
            Link(args.ChosenSuggestion as string ?? shown.Keys.FirstOrDefault());
        };

        panel.Children.Add(new TextBlock { Text = "Supporting notes", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(rows);
        panel.Children.Add(search);
        Render();
        return () => tokens;
    }

    // ---- Categories (MacTaskCollectionsView) ----

    private void AddCategoryRows(StackPanel panel, ContentDialog dialog, TaskData data)
    {
        panel.Children.Add(new MenuFlyoutSeparator());
        panel.Children.Add(BulkUi.Heading("Categories"));
        foreach (var category in data.Categories)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = category, VerticalAlignment = VerticalAlignment.Center });
            var remove = new Button { Content = "Remove…" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove category " + category);
            remove.Click += async (_, _) =>
            {
                dialog.Hide();
                var (title, detail, change) = TaskViews.DeleteCategoryReview(data, category);
                var confirm = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = detail, PrimaryButtonText = "Apply change", CloseButtonText = "Cancel", RequestedTheme = ActualTheme };
                if (await confirm.ShowAsync() == ContentDialogResult.Primary) await ApplyAsync(change);
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            panel.Children.Add(row);
        }
        var create = new Grid { ColumnSpacing = 6 };
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBox { PlaceholderText = "New category name" };
        create.Children.Add(name);
        var add = new Button { Content = "Add category" };
        add.Click += async (_, _) =>
        {
            if (name.Text.Trim().Length == 0) return;
            dialog.Hide();
            await ApplyAsync(new TaskChange.AddCategory(name.Text.Trim()));
        };
        Grid.SetColumn(add, 1);
        create.Children.Add(add);
        panel.Children.Add(create);
    }

    // ---- Task drafts (MacTaskDraftsView) ----

    private async Task ShowDraftsAsync()
    {
        var store = Drafts();
        store?.Reload();
        var panel = new StackPanel { Spacing = 8, MinWidth = 480 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Task drafts",
            Content = BulkUi.Scroll(panel, 480),
            CloseButtonText = "Done",
            RequestedTheme = ActualTheme,
        };
        var issue = BulkUi.Error(store?.Issue ?? _draftIssue ?? string.Empty);
        panel.Children.Add(BulkUi.Caption("Unfinished task changes stay privately on this PC. Save updates your vault; closing keeps the draft."));
        TaskDraft? open = null;
        foreach (var record in store?.Records ?? Array.Empty<TaskDraft>())
        {
            var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6), Background = BulkUi.Brush("CardBackgroundFillColorDefaultBrush") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(BulkUi.Body(record.Title));
            var isNew = _data?.Tasks.All(task => task.Id != record.Task.Id) ?? true;
            text.Children.Add(BulkUi.Caption((isNew ? "New task" : "Unsaved changes") + " · " + DateDisplay.DayTime(record.Date)));
            row.Children.Add(text);
            var openButton = new Button { Content = "Open" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(openButton, "Open draft " + record.Title);
            openButton.Click += (_, _) =>
            {
                open = record;
                dialog.Hide();
            };
            Grid.SetColumn(openButton, 1);
            row.Children.Add(openButton);
            var export = new Button { Content = "Export…" };
            export.Click += async (_, _) =>
            {
                try
                {
                    if (XamlRoot?.ContentIslandEnvironment is not { } environment) return;
                    var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(environment.AppWindowId) { SuggestedFileName = "Task draft" };
                    picker.FileTypeChoices.Add("JSON", [".json"]);
                    var file = await picker.PickSaveFileAsync();
                    if (file is not null) await File.WriteAllTextAsync(file.Path, record.Task.ShareDraft(), new System.Text.UTF8Encoding(false));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    issue.Text = error.Message;
                }
            };
            Grid.SetColumn(export, 2);
            row.Children.Add(export);
            var discard = new Button { Content = "Discard…" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(discard, "Discard draft " + record.Title);
            var confirming = false;
            discard.Click += (_, _) =>
            {
                if (!confirming)
                {
                    confirming = true;
                    discard.Content = "Discard draft";
                    issue.Text = "The task in your vault stays unchanged. Click Discard draft to remove this private draft.";
                    return;
                }
                try
                {
                    if (store?.Remove(record) == false) throw new NoteOperationException("This draft changed. Refresh before discarding it.");
                    panel.Children.Remove(row);
                    issue.Text = string.Empty;
                    UpdateDraftsButton();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
                {
                    issue.Text = error.Message;
                }
            };
            Grid.SetColumn(discard, 3);
            row.Children.Add(discard);
            panel.Children.Add(row);
        }
        if ((store?.Records.Count ?? 0) == 0 && (store?.Unreadable.Count ?? 0) == 0)
        {
            panel.Children.Add(BulkUi.Body("No task drafts. Unfinished tasks appear here until you save or discard them."));
        }
        if (store?.Unreadable.Count > 0)
        {
            panel.Children.Add(BulkUi.Heading("Preserved files need attention"));
            panel.Children.Add(BulkUi.Caption("These drafts could not be opened. Their original files are preserved."));
            foreach (var file in store.Unreadable) panel.Children.Add(BulkUi.Caption(file, 0.55));
        }
        panel.Children.Add(issue);
        await dialog.ShowAsync();
        if (open is { } chosen)
        {
            await EditAsync(_data?.Tasks.FirstOrDefault(task => task.Id == chosen.Task.Id), chosen);
        }
    }
}
