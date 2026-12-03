using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links.Files;

namespace Zerus.App.Links;

/// <summary>
/// File locations (<c>MacFileLocationsView</c>): shared location names in
/// <c>.zerus/file-locations.json</c>, each mapped to a folder on this PC.
/// Add, rename, choose folder, disconnect on this PC, remove unused.
/// </summary>
internal static class FileLocationsDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, Microsoft.UI.WindowId window, string root, FileMappings mappings)
    {
        var list = new StackPanel { Spacing = 12 };
        var issue = LinkUi.Caption(string.Empty, 1);
        issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        var warning = LinkUi.Caption(string.Empty, 1);
        var dialog = new ContentDialog { XamlRoot = xamlRoot, Title = "File locations", CloseButtonText = "Done" };
        // A ContentDialog can't open another one: a secondary prompt hides it,
        // runs, then the dialog is shown again.
        Func<Task>? pending = null;

        async Task Perform(Func<Task> action)
        {
            issue.Text = string.Empty;
            try
            {
                await action();
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
            }
            await Reload();
        }

        var drive = Models.GoogleDrive.Roots();

        async Task Reload()
        {
            list.Children.Clear();
            FileLocations definitions;
            Dictionary<string, int> usages;
            try
            {
                (definitions, usages) = await Task.Run(() =>
                {
                    var read = FileLocations.Read(root);
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var note in FileHubs.All(root))
                    {
                        if (note.Hub.LocationId is { } id) counts[id] = counts.GetValueOrDefault(id) + 1;
                    }
                    return (read, counts);
                });
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
                return;
            }
            warning.Text = definitions.Warning ?? string.Empty;
            if (definitions.Locations.Count == 0)
            {
                list.Children.Add(LinkUi.Caption("No file locations. Add a shared location for documents that live outside your vault."));
            }
            foreach (var location in definitions.Locations)
            {
                var card = new StackPanel { Spacing = 6, Padding = new Thickness(14), CornerRadius = new CornerRadius(8), Background = LinkUi.Brush("CardBackgroundFillColorDefaultBrush") };
                var title = new Grid();
                title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                title.Children.Add(new TextBlock { Text = location.Name, Style = LinkUi.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
                var rename = LinkUi.Button("Rename…", () => _ = Secondary(async () =>
                {
                    var name = await LinkUi.PromptAsync(xamlRoot, "Rename file location", "Shared name", location.Name, "Save name", "This name is shared with the vault. Each device chooses its own folder.");
                    if (name is not null) await Perform(() => Task.Run(() => FileLocations.Change(root, new FileLocationChange.Rename(location, name))));
                }), "Rename " + location.Name);
                Grid.SetColumn(rename, 1);
                title.Children.Add(rename);
                card.Children.Add(title);
                var folder = mappings.LocationFolder(location.Id);
                var driveLabel = folder is null ? null : Models.GoogleDrive.Label(folder, drive);
                card.Children.Add(LinkUi.Caption("On this PC: " + (folder is null ? "Not mapped" : driveLabel is null ? folder : $"{driveLabel} ({folder})")));
                var count = usages.GetValueOrDefault(location.Id);
                card.Children.Add(LinkUi.Caption($"{count} connected {(count == 1 ? "note" : "notes")}, including Trash."));
                if (folder is not null && !Directory.Exists(folder)) card.Children.Add(LinkUi.Caption("The mapped folder is unavailable. Choose it again.", 1));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                actions.Children.Add(LinkUi.Button("Choose folder…", () => _ = Perform(async () =>
                {
                    if (await LinkUi.PickFolderAsync(window) is { } chosen) await Task.Run(() => mappings.MapLocation(location.Id, chosen));
                }), "Choose folder for " + location.Name));
                if (drive.Count > 0)
                {
                    // Google Drive for desktop folders, mapped like any other folder on this PC.
                    var driveMenu = new MenuFlyout();
                    foreach (var (label, path) in Models.GoogleDrive.Folders(drive))
                    {
                        var target = path;
                        driveMenu.Items.Add(LinkUi.MenuItem(label, string.Empty, () => _ = Perform(() => Task.Run(() => mappings.MapLocation(location.Id, target)))));
                    }
                    var driveButton = new DropDownButton { Content = "Choose in Google Drive", Flyout = driveMenu };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(driveButton, "Choose in Google Drive for " + location.Name);
                    actions.Children.Add(driveButton);
                }
                if (folder is not null)
                {
                    actions.Children.Add(LinkUi.Button("Disconnect on this PC…", () => _ = Secondary(async () =>
                    {
                        if (await LinkUi.ConfirmAsync(xamlRoot, "Disconnect this folder on this PC?", "The shared location, note paths and original files stay in place. Choose its folder again to restore access on this PC.", "Disconnect"))
                        {
                            await Perform(() => Task.Run(() => mappings.MapLocation(location.Id, null)));
                        }
                    }), "Disconnect " + location.Name + " on this PC"));
                }
                var remove = LinkUi.Button("Remove unused…", () => _ = Secondary(async () =>
                {
                    if (await LinkUi.ConfirmAsync(xamlRoot, "Remove this unused location?", "This removes its shared name. Folders and files stay in place. A location used by any note, including Trash, cannot be removed.", "Remove location"))
                    {
                        await Perform(() => Task.Run(() => FileLocations.Change(root, new FileLocationChange.Remove(location))));
                    }
                }), "Remove unused location " + location.Name);
                remove.IsEnabled = count == 0;
                actions.Children.Add(remove);
                card.Children.Add(actions);
                list.Children.Add(card);
            }
        }

        Task Secondary(Func<Task> prompt)
        {
            pending = prompt;
            dialog.Hide();
            return Task.CompletedTask;
        }

        var add = LinkUi.Button("Add location…", () => _ = Secondary(async () =>
        {
            var name = await LinkUi.PromptAsync(xamlRoot, "New file location", "Shared name", string.Empty, "Save name", "This name is shared with the vault. Each device chooses its own folder.");
            if (name is not null) await Perform(() => Task.Run(() => FileLocations.Change(root, new FileLocationChange.Add(Guid.NewGuid().ToString("D"), name))));
        }));
        var content = new StackPanel { Spacing = 12, MinWidth = 520 };
        content.Children.Add(LinkUi.Caption("Share a location name across your vault, then choose its folder on this PC. Connected notes keep relative paths; folder access stays on this device."));
        content.Children.Add(warning);
        content.Children.Add(issue);
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380 });
        content.Children.Add(add);
        content.Children.Add(LinkUi.Caption("New original connections inside a mapped folder use its relative paths. Existing device-only connections keep their binding; replace their document to use a new location."));
        dialog.Content = content;
        await Reload();
        while (true)
        {
            pending = null;
            await dialog.ShowAsync();
            if (pending is not { } next) break;
            await next();
        }
    }
}
