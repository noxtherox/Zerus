using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Bulk;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Cleanup;

namespace Zerus.App;

/// <summary>
/// Deleted revisions (the revisions half of macOS "Deleted folders and
/// revisions…", MacRecentlyDeletedView): discarded revisions of live notes,
/// Restore one, or permanently delete them all after a review
/// (<see cref="RevisionTrash"/>). Deleted folders have their own dialog.
/// </summary>
public sealed partial class MainWindow
{
    private async Task ShowDeletedRevisionsAsync()
    {
        if (_library is not { } library) return;
        var root = library.Root;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Deleted revisions",
            CloseButtonText = "Done",
            RequestedTheme = BulkUi.Theme,
        };
        var issue = BulkUi.Error(string.Empty);
        var panel = new StackPanel { Spacing = 8, MinWidth = 520 };
        dialog.Content = BulkUi.Scroll(panel, 520);
        RevisionTrashSnapshot? snapshot = null;
        RevisionTrashPlan? purge = null;

        async Task LoadAsync()
        {
            panel.Children.Clear();
            purge = null;
            try
            {
                snapshot = await Task.Run(() => RevisionTrash.Snapshot(root));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                panel.Children.Add(BulkUi.Error(error.Message));
                dialog.PrimaryButtonText = string.Empty;
                return;
            }
            panel.Children.Add(BulkUi.Caption("Revisions you deleted from a note stay here until they are permanently removed. Restoring brings a revision back to its note’s revision list; the note’s text is unchanged."));
            var entries = snapshot.Entries;
            if (entries.Count == 0)
            {
                panel.Children.Add(BulkUi.Body("No deleted revisions."));
            }
            foreach (var entry in entries)
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6), Background = BulkUi.Brush("CardBackgroundFillColorDefaultBrush") };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(BulkUi.Body(entry.Title));
                var deleted = DateTimeOffset.TryParse(entry.Revision.DeletedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTimeOffset?)null;
                text.Children.Add(BulkUi.Caption((entry.NotePath ?? "Note unavailable") + (deleted is { } date ? " · deleted " + DateDisplay.DayTime(date) : string.Empty)));
                row.Children.Add(text);
                var restore = new Button { Content = "Restore", IsEnabled = entry.CanRestore, VerticalAlignment = VerticalAlignment.Center };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(restore, "Restore " + entry.Title);
                restore.Click += async (_, _) =>
                {
                    issue.Text = string.Empty;
                    try
                    {
                        if (entry.NotePath is { } notePath && _session?.RelativePath == notePath && !await SaveForBulkAsync("Couldn't restore this revision")) return;
                        await Task.Run(() => RevisionTrash.ApplyRestore(root, RevisionTrash.PrepareRestore(root, entry)));
                        if (entry.NotePath is { } path) await AfterBulkChangeAsync(new[] { path }, Array.Empty<string>(), null, null);
                        await LoadAsync();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
                    {
                        issue.Text = error.Message;
                    }
                };
                Grid.SetColumn(restore, 1);
                row.Children.Add(restore);
                panel.Children.Add(row);
            }
            foreach (var problem in snapshot.Problems.Concat(snapshot.Pending)) panel.Children.Add(BulkUi.Caption(problem));
            panel.Children.Add(issue);
            dialog.PrimaryButtonText = entries.Count > 0 ? "Delete all permanently…" : string.Empty;
            dialog.Title = "Deleted revisions";
        }

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (snapshot is null) return;
            var deferral = args.GetDeferral();
            try
            {
                if (purge is null)
                {
                    var current = snapshot;
                    purge = await Task.Run(() => RevisionTrash.PreparePurge(root, current));
                    panel.Children.Clear();
                    panel.Children.Add(BulkUi.Heading($"Permanently remove {BulkUi.Plural(purge.Deleted.Count, "deleted revision", "deleted revisions")} and {BulkUi.Plural(purge.RemovedFiles.Count, "unreferenced file", "unreferenced files")}. This cannot be undone."));
                    panel.Children.Add(BulkUi.Caption("Space to free: " + (purge.BytesRemoved / 1024.0).ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " KB"));
                    foreach (var entry in purge.Deleted) panel.Children.Add(BulkUi.Body(entry.Title));
                    if (purge.RemovedFiles.Count > 0)
                    {
                        panel.Children.Add(BulkUi.Heading("Unreferenced files"));
                        foreach (var file in purge.RemovedFiles) panel.Children.Add(BulkUi.Caption(file, 0.55));
                    }
                    panel.Children.Add(issue);
                    dialog.Title = "Permanently delete these revisions?";
                    dialog.PrimaryButtonText = "Delete permanently";
                    return;
                }
                var reviewed = purge;
                await Task.Run(() => RevisionTrash.ApplyPurge(root, reviewed));
                await LoadAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                issue.Text = error.Message;
                purge = null;
                dialog.PrimaryButtonText = string.Empty;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await LoadAsync();
        await dialog.ShowAsync();
    }
}
