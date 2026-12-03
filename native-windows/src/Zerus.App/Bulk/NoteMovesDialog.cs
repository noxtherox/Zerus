using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App.Bulk;

/// <summary>
/// Move to folder… for the selected notes (macOS MacNoteMovesView): choose
/// an existing folder or type a new path, review every destination
/// (numbered when the name is taken) and the notes that will be skipped,
/// then move with a progress bar; the results offer Review Undo and Open
/// destination, and after an undo, Review Redo.
/// </summary>
internal static class NoteMovesDialog
{
    private const string RootLabel = "Vault root";

    public static async Task ShowAsync(MainWindow window, XamlRoot xamlRoot, VaultLibrary library, IReadOnlyList<string> paths)
    {
        var root = library.Root;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = $"Move {BulkUi.Plural(paths.Count, "note", "notes")}",
            PrimaryButtonText = "Review moves",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };
        var issue = BulkUi.Error(string.Empty);
        var folders = new ComboBox { Header = "Destination", MinWidth = 360 };
        folders.Items.Add(new ComboBoxItem { Content = RootLabel, Tag = string.Empty });
        foreach (var folder in library.FolderPaths()) folders.Items.Add(new ComboBoxItem { Content = folder, Tag = folder });
        folders.SelectedIndex = 0;
        var newFolder = new TextBox { Header = "New folder (optional, e.g. Projects/Research)", MinWidth = 360 };
        newFolder.TextChanged += (_, _) => folders.IsEnabled = newFolder.Text.Trim().Length == 0;
        var choose = new StackPanel { Spacing = 12, MinWidth = 520 };
        choose.Children.Add(BulkUi.Caption("Choose an existing folder or enter a new path. Conflicting filenames receive a numbered name. Review every destination and any unavailable notes before moving."));
        choose.Children.Add(folders);
        choose.Children.Add(newFolder);
        choose.Children.Add(issue);
        dialog.Content = choose;

        string Destination() => newFolder.Text.Trim() is { Length: > 0 } typed ? typed : (folders.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

        NoteMoveReview? review = null;
        StackPanel? reviewPanel = null;
        NoteMoveResult? result = null;
        string? historyId = null;
        var destination = string.Empty;
        var openDestination = false;

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                if (review is null)
                {
                    destination = Destination();
                    var target = destination;
                    review = await Task.Run(() => NoteMoveBatch.Prepare(root, paths, target, Recovery.NoteDraftQueue.Guard(root)));
                    var panel = new StackPanel { Spacing = 10, MinWidth = 520 };
                    panel.Children.Add(BulkUi.Caption("Moves maintain note identities, paired relations, incoming links and relative attachment references. Attachment files stay in place."));
                    foreach (var move in review.Moves)
                    {
                        panel.Children.Add(BulkUi.Heading(move.Title));
                        panel.Children.Add(BulkUi.Caption(move.Source + " → " + move.Destination));
                    }
                    Issues(panel, review.Skipped, "Will skip");
                    if (review.Warnings.Count > 0)
                    {
                        panel.Children.Add(BulkUi.Heading("Reference warnings"));
                        foreach (var warning in review.Warnings) panel.Children.Add(BulkUi.Caption(warning));
                    }
                    panel.Children.Add(BulkUi.Caption("Each note moves through its own saved change. If a later move is blocked, completed moves remain saved and the result lists the notes still in place."));
                    BulkUi.Adopt(panel, issue);
                    reviewPanel = panel;
                    dialog.Content = BulkUi.Scroll(panel, 520);
                    dialog.PrimaryButtonText = review.Moves.Count > 0 ? "Move notes" : string.Empty;
                    dialog.SecondaryButtonText = "Back";
                    return;
                }
                if (result is null)
                {
                    var reviewed = review;
                    dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
                    // Progress (MacNoteMovesView): moved or failed notes of the reviewed total.
                    var bar = new ProgressBar { Maximum = Math.Max(1, reviewed.Moves.Count), Value = 0 };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, "Moving notes");
                    var counter = BulkUi.Caption($"0 of {reviewed.Moves.Count}");
                    reviewPanel?.Children.Add(bar);
                    reviewPanel?.Children.Add(counter);
                    var queue = dialog.DispatcherQueue;
                    void Progress(int done, int total) => queue.TryEnqueue(() =>
                    {
                        if (done < bar.Value) return;
                        bar.Maximum = Math.Max(1, total);
                        bar.Value = done;
                        counter.Text = $"{done} of {total}";
                    });
                    result = await Task.Run(() =>
                    {
                        // commitNoteMoves: new destination levels get a suggested icon afterwards.
                        var previous = FolderIconSuggestions.Folders(reviewed.Root);
                        var applied = NoteMoveBatch.Apply(reviewed, Recovery.NoteDraftQueue.Guard(reviewed.Root), Progress);
                        var destinations = applied.Moved.Select(move => move.Destination.LastIndexOf('/') is var slash and >= 0 ? move.Destination[..slash] : string.Empty);
                        return FolderIconSuggestions.Suggest(reviewed.Root, destinations, previous, Models.FolderIcons.Keywords()) is { } warning
                            ? applied with { Warnings = (NoteMoveIssue[])[.. applied.Warnings, new NoteMoveIssue("Destination folders", warning)] }
                            : applied;
                    });
                    var mapping = result.Moved.ToDictionary(move => move.Source, move => move.Destination, StringComparer.Ordinal);
                    // Other notes whose links were rewritten are re-read too.
                    var changed = result.UndoRecord?.ChangedPaths ?? Array.Empty<string>();
                    var keep = paths.Where(path => !mapping.ContainsKey(path)).ToList();
                    await window.AfterMovesAsync(mapping, changed, keep);
                    dialog.Title = "Move results";
                    var panel = new StackPanel { Spacing = 10, MinWidth = 520 };
                    panel.Children.Add(BulkUi.Heading($"{result.Moved.Count} moved · {result.Skipped.Count} skipped · {result.Failed.Count} not moved"));
                    foreach (var move in result.Moved) panel.Children.Add(BulkUi.Body("✓ " + move.Destination));
                    Issues(panel, result.Skipped, "Skipped");
                    Issues(panel, result.Failed, "Not moved");
                    Issues(panel, result.Warnings, "Metadata warnings");
                    if (result.UndoRecord is { } record)
                    {
                        historyId = record.Id;
                        panel.Children.Add(BulkUi.Caption("Review Undo here or later in Organization history. Later edits to affected notes or references block Undo and Redo. Unrelated notes are preserved."));
                    }
                    panel.Children.Add(BulkUi.Caption("Completed moves stay saved. Skipped and blocked notes remain selected so you can resolve them and try again."));
                    BulkUi.Adopt(panel, issue);
                    dialog.Content = BulkUi.Scroll(panel, 520);
                    dialog.PrimaryButtonText = historyId is null ? string.Empty : "Review Undo";
                    dialog.SecondaryButtonText = "Open destination";
                    dialog.CloseButtonText = "Done";
                    dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
                    return;
                }
                // Review Undo: close this sheet and open the move history review.
                args.Cancel = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
            {
                issue.Text = error.Message;
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            if (result is not null)
            {
                openDestination = true;
                return;
            }
            // Back to the destination choice.
            args.Cancel = true;
            review = null;
            BulkUi.Adopt(choose, issue);
            dialog.Content = choose;
            dialog.PrimaryButtonText = "Review moves";
            dialog.SecondaryButtonText = string.Empty;
        };
        var closed = await dialog.ShowAsync();
        if (openDestination)
        {
            window.OpenFolderCollection(destination);
        }
        else if (closed == ContentDialogResult.Primary && historyId is not null && result is not null)
        {
            // Review Undo, then (MacNoteMovesView) Review Redo after an undo, and so on.
            var undo = true;
            while (await MoveHistoryDialog.ShowAsync(xamlRoot, root, historyId, undo, async (changed, removed, mapping) => await window.AfterMovesAsync(mapping, changed, null), null))
            {
                var undone = undo;
                undo = !undo;
                switch (await AfterHistoryAsync(xamlRoot, result, undone))
                {
                    case ContentDialogResult.Primary:
                        continue;
                    case ContentDialogResult.Secondary:
                        window.OpenFolderCollection(destination);
                        break;
                }
                break;
            }
        }
    }

    /// <summary>The results sheet again after Undo or Redo was applied.</summary>
    private static async Task<ContentDialogResult> AfterHistoryAsync(XamlRoot xamlRoot, NoteMoveResult result, bool undone)
    {
        var panel = new StackPanel { Spacing = 10, MinWidth = 520 };
        panel.Children.Add(BulkUi.Heading($"{result.Moved.Count} moved · {result.Skipped.Count} skipped · {result.Failed.Count} not moved"));
        panel.Children.Add(BulkUi.Caption(undone
            ? "Moves undone. Original paths and references restored. You can review Redo."
            : "Review Undo here or later in Organization history. Later edits to affected notes or references block Undo and Redo. Unrelated notes are preserved."));
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Move results",
            Content = panel,
            PrimaryButtonText = undone ? "Review Redo" : "Review Undo",
            SecondaryButtonText = "Open destination",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = BulkUi.Theme,
        };
        return await dialog.ShowAsync();
    }

    private static void Issues(StackPanel panel, IReadOnlyList<NoteMoveIssue> rows, string title)
    {
        if (rows.Count == 0) return;
        panel.Children.Add(BulkUi.Heading(title));
        foreach (var row in rows)
        {
            panel.Children.Add(BulkUi.Body(row.Path));
            panel.Children.Add(BulkUi.Caption(row.Reason));
        }
    }
}
