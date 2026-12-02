using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;

namespace Zerus.App.Bulk;

/// <summary>
/// Rename or move a folder after a review (<c>MacFolderReview</c>): the new
/// path, then "Review changes" shows the destination, the files and folders
/// that move, and the notes whose references or settings are rewritten;
/// "Rename folder" applies exactly that plan. Notes with a retained
/// recovery draft block the rename, as they block note moves.
/// </summary>
internal static class FolderRenameDialog
{
    /// <summary>Returns the applied plan, or null when cancelled.</summary>
    public static async Task<FolderRenamePlan?> ShowAsync(XamlRoot xamlRoot, string root, string folder, Func<Task<bool>> save)
    {
        var box = new TextBox { Header = "New folder path", Text = folder, MinWidth = 420 };
        box.SelectAll();
        var issue = BulkUi.Error(string.Empty);
        var body = new StackPanel { Spacing = 10, MinWidth = 460 };
        var intro = BulkUi.Caption("Review the files and references affected before applying this rename. Change the name or the path (e.g. Archive/" + folder[(folder.LastIndexOf('/') + 1)..] + ").");
        body.Children.Add(BulkUi.Caption(folder));
        body.Children.Add(box);
        body.Children.Add(intro);
        body.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Rename folder",
            Content = body,
            PrimaryButtonText = "Review changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0 && box.Text.Trim() != folder;
        dialog.IsPrimaryButtonEnabled = false;
        FolderRenamePlan? plan = null;
        FolderRenamePlan? applied = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            issue.Text = string.Empty;
            try
            {
                if (plan is null)
                {
                    if (!await save())
                    {
                        issue.Text = "Save the current note before reviewing changes.";
                        return;
                    }
                    var target = FolderOperations.CleanForWindows(box.Text);
                    var guard = Recovery.NoteDraftQueue.Guard(root);
                    var prepared = await Task.Run(() =>
                    {
                        var result = FolderOperations.PrepareRename(root, folder, target);
                        var drafted = guard is null ? null : result.Tree.Files.Keys
                            .Select(file => folder + "/" + file)
                            .FirstOrDefault(path => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && guard(path));
                        return (result, drafted);
                    });
                    if (prepared.drafted is { } drafted)
                    {
                        issue.Text = $"A retained recovery draft exists for {drafted}. Export or discard it in Note Recovery Drafts… before renaming this folder.";
                        return;
                    }
                    plan = prepared.result;
                    box.IsEnabled = false;
                    body.Children.Remove(intro);
                    body.Children.Insert(body.Children.IndexOf(issue), Review(plan));
                    dialog.PrimaryButtonText = "Rename folder";
                    return;
                }
                var reviewed = plan;
                if (!await save())
                {
                    issue.Text = "The vault changed or saving is blocked. Review the folder again.";
                    return;
                }
                await Task.Run(() => FolderOperations.ApplyRename(root, reviewed));
                applied = reviewed;
                dialog.Hide();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
            {
                issue.Text = error.Message;
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        return applied;
    }

    private static StackPanel Review(FolderRenamePlan plan)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(BulkUi.Heading($"Move to “{plan.Destination}”"));
        panel.Children.Add(BulkUi.Body($"{BulkUi.Plural(plan.Tree.Files.Count, "file", "files")} and {BulkUi.Plural(plan.Tree.Directories.Count, "folder", "folders")}. References, task links and folder settings are updated together."));
        var changed = plan.ChangedFiles.Where(path => path.StartsWith(".zerus/", StringComparison.Ordinal) && !path.StartsWith(".zerus/native-folder-renames/", StringComparison.Ordinal)).ToList();
        panel.Children.Add(BulkUi.Caption(BulkUi.Plural(plan.UpdatedNotes.Count, "note", "notes") + " updated · " + BulkUi.Plural(plan.RewrittenLinks, "link", "links") + " rewritten"));
        if (plan.UpdatedNotes.Count > 0 || changed.Count > 0)
        {
            var list = BulkUi.Caption(string.Join("\n", plan.UpdatedNotes.Concat(changed).Distinct(StringComparer.Ordinal)), 0.9);
            panel.Children.Add(BulkUi.Scroll(list, 160));
        }
        return panel;
    }
}
