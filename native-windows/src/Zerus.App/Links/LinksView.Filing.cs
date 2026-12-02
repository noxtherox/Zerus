using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Bulk;
using Zerus.Core.Links;

namespace Zerus.App.Links;

/// <summary>
/// Filing a saved link into a vault folder from the Links view (macOS note
/// menu "Move to folder"): an ordinary note move, so incoming links are
/// rewritten, a taken name gets a number, and <c>.zerus/links.json</c> drops
/// the unfiled path in the same transaction. The note keeps its link ID, so
/// it stays in Saved links.
/// </summary>
internal sealed partial class LinksView
{
    private const string RootLabel = "Vault root";

    private MenuFlyoutSubItem FolderMenu(SavedLinkNote link)
    {
        var menu = new MenuFlyoutSubItem { Text = "Move to folder", Icon = new FontIcon { Glyph = "" } };
        var current = link.Unfiled ? null : link.Path.Contains('/', StringComparison.Ordinal) ? link.Path[..link.Path.LastIndexOf('/')] : string.Empty;
        List<string> folders;
        try
        {
            folders = VaultFolders.List(_root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            folders = [];
        }
        if (current != string.Empty)
        {
            menu.Items.Add(LinkUi.MenuItem(RootLabel, "", () => LinkUi.Fire(FileAsync(link, string.Empty))));
        }
        foreach (var folder in folders.Where(folder => folder != current))
        {
            menu.Items.Add(LinkUi.MenuItem(folder, "", () => LinkUi.Fire(FileAsync(link, folder))));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LinkUi.MenuItem("New folder…", "", () => LinkUi.Fire(FileInNewFolderAsync(link))));
        return menu;
    }

    private async Task FileInNewFolderAsync(SavedLinkNote link)
    {
        var name = new TextBox { Header = "New folder (e.g. Projects/Research)", MinWidth = 360 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "New folder");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Move “{link.Title}” to a new folder",
            Content = name,
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ActualTheme,
            IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Trim('/').Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await FileAsync(link, name.Text.Trim().Trim('/'));
    }

    /// <summary>Moves the link's note to <paramref name="folder"/> ("" is the
    /// vault root), creating the folder when needed.</summary>
    internal async Task FileAsync(SavedLinkNote link, string folder)
    {
        if (await _pane.CloseAsync() is { } failure)
        {
            _issue.Text = failure;
            return;
        }
        try
        {
            var (moved, problem) = await Task.Run(() =>
            {
                var review = NoteMoveBatch.Prepare(_root, (string[])[link.Path], folder);
                if (review.Moves.Count == 0)
                {
                    return ((string?)null, (review.Skipped.Count > 0 ? review.Skipped[0].Reason : null) ?? "This link couldn't be moved.");
                }
                var result = NoteMoveBatch.Apply(review);
                return result.Moved.Count == 1
                    ? (result.Moved[0].Destination, (string?)null)
                    : (null, (result.Failed.Count > 0 ? result.Failed[0].Reason : null) ?? (result.Skipped.Count > 0 ? result.Skipped[0].Reason : null) ?? "This link couldn't be moved.");
            });
            _issue.Text = problem ?? string.Empty;
            _selected = null;
            if (moved is not null) _vaultChanged();
            await ReloadAsync(moved ?? link.Path);
        }
        catch (Exception error) when (error is NoteOperationException or VaultException or IOException or UnauthorizedAccessException or EditException)
        {
            _issue.Text = error.Message;
            _selected = null;
            await ReloadAsync(link.Path);
        }
    }
}
