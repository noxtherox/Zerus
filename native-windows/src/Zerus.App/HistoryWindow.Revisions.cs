using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Deliberate revision actions (macOS MacRecoveryView): New revision…, Make
/// current… and Move revision to Trash…, each reviewed before the Apple
/// journal writes the note, its revision index and frozen file copies.
/// </summary>
internal sealed partial class HistoryWindow
{
    private Button? _newRevision;
    private Button? _makeCurrent;
    private Button? _trashRevision;
    private Button? _trashWholeNote;
    private TextBlock? _onlyRevisionHint;

    private StackPanel BuildRevisionActions()
    {
        _onlyRevisionHint ??= new TextBlock
        {
            Text = "This is the only revision. Move the whole note to Trash to remove it.",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75,
            Visibility = Visibility.Collapsed,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in RevisionButtons()) row.Children.Add(button);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(_onlyRevisionHint);
        panel.Children.Add(row);
        return panel;
    }

    private Button[] RevisionButtons()
    {
        _newRevision ??= Wire(new Button { Content = "New revision…" }, () => RevisionAction.Create);
        _makeCurrent ??= Wire(new Button { Content = "Make current…" }, () => Selected is { } entry ? new RevisionAction(RevisionActionKind.Promote, entry.Id) : null);
        _trashRevision ??= Wire(new Button { Content = "Move revision to Trash…" }, () => Selected is { } entry ? new RevisionAction(RevisionActionKind.Trash, entry.Id) : null);
        if (_trashWholeNote is null)
        {
            _trashWholeNote = new Button { Content = "Move whole note to Trash…", Visibility = Visibility.Collapsed };
            _trashWholeNote.Click += async (_, _) => await ConfirmTrashWholeNoteAsync();
        }
        UpdateRevisionButtons();
        return [_newRevision, _makeCurrent, _trashRevision, _trashWholeNote];
    }

    private Button Wire(Button button, Func<RevisionAction?> action)
    {
        button.Click += async (_, _) =>
        {
            if (action() is { } chosen) await ReviewRevisionAsync(chosen);
        };
        return button;
    }

    private void UpdateRevisionButtons()
    {
        if (_newRevision is null || _makeCurrent is null || _trashRevision is null || _trashWholeNote is null || _onlyRevisionHint is null) return;
        var revisions = _listing?.Revisions.Count ?? 0;
        var trashed = NoteOperations.IsTrashed(_notePath);
        var onlyRevision = revisions == 1;
        var entry = Selected is { Kind: HistoryEntryKind.Revision, Incomplete: false } selected ? selected : null;
        _newRevision.IsEnabled = _listing is not null && _listing.RevisionIssue is null && !trashed;
        _makeCurrent.IsEnabled = entry is { Current: false } && !trashed;
        _onlyRevisionHint.Visibility = onlyRevision && !trashed ? Visibility.Visible : Visibility.Collapsed;
        var offerWholeNote = onlyRevision && !trashed && _trashNote is not null;
        _trashWholeNote.Visibility = offerWholeNote ? Visibility.Visible : Visibility.Collapsed;
        _trashWholeNote.IsEnabled = offerWholeNote;
        _trashRevision.Visibility = offerWholeNote ? Visibility.Collapsed : Visibility.Visible;
        _trashRevision.IsEnabled = entry is not null && revisions > 1 && !trashed;
    }

    private async Task ConfirmTrashWholeNoteAsync()
    {
        if (_trashNote is null || Content?.XamlRoot is not { } xamlRoot) return;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Move the whole note to Trash?",
            Content = new TextBlock
            {
                Text = "This is the note's only remaining revision. The note and all its versions stay together in Trash, where you can restore them.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Move note to Trash",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await _trashNote();
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _detail.Text = error.Message;
        }
    }

    private async Task ReviewRevisionAsync(RevisionAction action)
    {
        RevisionPlan plan;
        try
        {
            await CheckRetainedDraftAsync();
            var expected = _currentRevision();
            plan = await Task.Run(() =>
            {
                var snapshot = RevisionEditing.Snapshot(_root, _notePath);
                if (Metadata.ContentRevision(snapshot.Content) != expected)
                {
                    throw new NoteOperationException("The note changed on disk or has unsaved edits. Close Version History, let the note save or reload, then try again.");
                }
                return RevisionEditing.Prepare(snapshot, action);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or System.Text.Json.JsonException)
        {
            _detail.Text = error.Message;
            return;
        }

        ShowRevisionReview(plan, source: false);
    }

    /// <summary>The revision review (MacRecoveryView reviewPane): the current
    /// note beside the result after confirmation, the frozen file count, and
    /// the full text comparison, before the journal writes anything.</summary>
    private void ShowRevisionReview(RevisionPlan plan, bool source)
    {
        var action = plan.Action;
        _review.Children.Clear();
        _review.RowDefinitions.Clear();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
        {
            _review.RowDefinitions.Add(new RowDefinition { Height = height });
        }
        var title = NoteOperations.AppleTitle(_notePath, plan.Snapshot.Content);
        _review.Children.Add(new TextBlock { Text = action.Label + " · " + title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        var explanation = new TextBlock { Text = action.Explanation, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
        Grid.SetRow(explanation, 1);
        _review.Children.Add(explanation);
        var toggle = new CheckBox { Content = "Show Markdown & properties", IsChecked = source };
        toggle.Checked += (_, _) => ShowRevisionReview(plan, source: true);
        toggle.Unchecked += (_, _) => ShowRevisionReview(plan, source: false);
        Grid.SetRow(toggle, 2);
        _review.Children.Add(toggle);

        var columns = new Grid { ColumnSpacing = 12 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.Children.Add(Comparison("Current note", HistoryPreview.Build(plan.Snapshot.Content, source, reference => HistoryPreview.VaultImage(_root, _notePath, reference))));
        var result = Comparison("Result after confirmation", HistoryPreview.Build(plan.Content, source, reference => HistoryPreview.VaultImage(_root, _notePath, reference)));
        Grid.SetColumn(result, 1);
        columns.Children.Add(result);
        Grid.SetRow(columns, 3);
        _review.Children.Add(columns);

        var details = new StackPanel { Spacing = 6 };
        if (plan.CopiedFiles > 0)
        {
            details.Children.Add(new TextBlock
            {
                Text = plan.CopiedFiles == 1 ? "1 linked-file snapshot will be saved with the revisions." : $"{plan.CopiedFiles} linked-file snapshots will be saved with the revisions.",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        // Every changed line stays reviewable, including properties.
        details.Children.Add(DifferenceView.Expandable("Text changes", plan.Snapshot.Content, plan.Content, maxListHeight: 220));
        Grid.SetRow(details, 4);
        _review.Children.Add(details);
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], IsTextSelectionEnabled = true };
        Grid.SetRow(issue, 5);
        _review.Children.Add(issue);

        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Button { Content = "Back" };
        var cancel = new Button { Content = "Cancel" };
        var confirm = new Button
        {
            Content = action.Kind switch { RevisionActionKind.Create => "Create revision", RevisionActionKind.Promote => "Make current", _ => "Move to Trash" },
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        back.Click += (_, _) => CloseReview();
        cancel.Click += (_, _) => CloseReview();
        confirm.Click += async (_, _) =>
        {
            confirm.IsEnabled = back.IsEnabled = cancel.IsEnabled = false;
            try
            {
                await CheckRetainedDraftAsync();
                await Task.Run(() => RevisionEditing.Apply(_root, plan));
                CloseReview();
                await _restored();
                await LoadAsync();
                if (action.Kind != RevisionActionKind.Trash) _detail.Text = "Revision saved. The current revision is now the newest one.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
            {
                issue.Text = error.Message;
                back.IsEnabled = cancel.IsEnabled = true;
            }
        };
        buttons.Children.Add(back);
        Grid.SetColumn(cancel, 2);
        buttons.Children.Add(cancel);
        Grid.SetColumn(confirm, 3);
        buttons.Children.Add(confirm);
        Grid.SetRow(buttons, 6);
        _review.Children.Add(buttons);
        _browser.Visibility = Visibility.Collapsed;
        _review.Visibility = Visibility.Visible;
    }
}
