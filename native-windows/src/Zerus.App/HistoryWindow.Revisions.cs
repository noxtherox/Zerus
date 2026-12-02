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

    private Button[] RevisionButtons()
    {
        _newRevision ??= Wire(new Button { Content = "New revision…" }, () => RevisionAction.Create);
        _makeCurrent ??= Wire(new Button { Content = "Make current…" }, () => Selected is { } entry ? new RevisionAction(RevisionActionKind.Promote, entry.Id) : null);
        _trashRevision ??= Wire(new Button { Content = "Move revision to Trash…" }, () => Selected is { } entry ? new RevisionAction(RevisionActionKind.Trash, entry.Id) : null);
        UpdateRevisionButtons();
        return [_newRevision, _makeCurrent, _trashRevision];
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
        if (_newRevision is null || _makeCurrent is null || _trashRevision is null) return;
        var revisions = _listing?.Revisions.Count ?? 0;
        var entry = Selected is { Kind: HistoryEntryKind.Revision, Incomplete: false } selected ? selected : null;
        _newRevision.IsEnabled = _listing is not null && _listing.RevisionIssue is null;
        _makeCurrent.IsEnabled = entry is { Current: false };
        _trashRevision.IsEnabled = entry is not null && revisions > 1;
    }

    private async Task ReviewRevisionAsync(RevisionAction action)
    {
        if (Content is not FrameworkElement root) return;
        RevisionPlan plan;
        try
        {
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

        var body = new StackPanel { Spacing = 10, MaxWidth = 560 };
        body.Children.Add(new TextBlock { Text = action.Explanation, TextWrapping = TextWrapping.Wrap });
        if (plan.CopiedFiles > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = plan.CopiedFiles == 1 ? "1 linked-file snapshot will be saved with the revisions." : $"{plan.CopiedFiles} linked-file snapshots will be saved with the revisions.",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        if (action.Kind != RevisionActionKind.Create)
        {
            body.Children.Add(Bulk.BulkUi.Difference("Text changes", NoteHistory.Stripped(plan.Snapshot.Content), NoteHistory.Stripped(plan.Content)));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = action.Label,
            Content = new ScrollViewer { Content = body, MaxHeight = 480 },
            PrimaryButtonText = action.Kind switch { RevisionActionKind.Create => "Create revision", RevisionActionKind.Promote => "Make current", _ => "Move to Trash" },
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await Task.Run(() => RevisionEditing.Apply(_root, plan));
            await _restored();
            await LoadAsync();
            if (action.Kind != RevisionActionKind.Trash) _detail.Text = "Revision saved. The current revision is now the newest one.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            _detail.Text = error.Message;
        }
    }
}
