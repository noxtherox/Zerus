using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links.Files;

namespace Zerus.App.Links;

/// <summary>
/// Add / Link / Replace document (<c>MacFileHubEditor</c> and
/// <c>MacWorkspace.saveFileHub</c>): choose a file and how it is kept —
/// copied into the vault, the original connection, or the connection plus
/// a backup copy — then write the note in one transaction.
/// </summary>
internal static class FileHubDialog
{
    public static string StorageTitle(FileStorage storage) => storage switch
    {
        FileStorage.Copy => "Copy into vault",
        FileStorage.External => "Keep original connection",
        _ => "Keep connection and backup",
    };

    public static string StorageDetail(FileStorage storage) => storage switch
    {
        FileStorage.Copy => "A portable copy is stored in the vault and syncs with it. Changes to the original aren't followed.",
        FileStorage.External => "The note opens the original where it is. Other devices need the file in the vault or a mapped file location.",
        _ => "The note opens the original, and a frozen copy is kept in the vault as a backup.",
    };

    /// <summary>Shows the dialog; returns the saved note's path, or null when cancelled.</summary>
    /// <param name="folders">Vault folders offered for a new note.</param>
    public static async Task<string?> ShowAsync(XamlRoot xamlRoot, Microsoft.UI.WindowId window, string root, FileMappings mappings,
        string? notePath, string? expectedContent, string? initialSource, FileStorage initialStorage = FileStorage.Copy, IReadOnlyList<string>? folders = null, string? defaultFolder = null)
    {
        var original = expectedContent is null ? null : FileHub.From(expectedContent);
        string? source = null;
        FileLocations? locations = null;
        string? locationIssue = null;
        try
        {
            locations = await Task.Run(() => FileLocations.Read(root));
            locationIssue = locations.Warning;
        }
        catch (Exception problem) when (problem is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            locationIssue = problem.Message;
        }

        var chosenName = new TextBlock { Text = "Choose a document", Style = LinkUi.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        var chosenPath = LinkUi.Caption(string.Empty);
        var title = new TextBox { Header = "Note title", MinWidth = 420 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(title, "Note title");
        var error = LinkUi.Caption(string.Empty, 1);
        error.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        ContentDialog? dialog = null;
        void Select(string path)
        {
            source = path;
            chosenName.Text = Path.GetFileName(path);
            chosenPath.Text = path;
            if (title.Text.Trim().Length == 0) title.Text = Path.GetFileNameWithoutExtension(path);
            error.Text = string.Empty;
            if (dialog is not null) dialog.IsPrimaryButtonEnabled = true;
        }
        var choose = LinkUi.Button("Choose file…", async () =>
        {
            if (await LinkUi.PickFileAsync(window, "*") is { } picked) Select(picked);
        });
        var chooser = new Grid { ColumnSpacing = 10 };
        chooser.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chooser.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chosen = new StackPanel { Spacing = 2 };
        chosen.Children.Add(chosenName);
        chosen.Children.Add(chosenPath);
        chooser.Children.Add(chosen);
        Grid.SetColumn(choose, 1);
        chooser.Children.Add(choose);

        var storage = new RadioButtons { Header = "Storage" };
        var detail = LinkUi.Caption(string.Empty);
        foreach (var kind in Enum.GetValues<FileStorage>())
        {
            var radio = new RadioButton { Content = StorageTitle(kind), Tag = kind };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, StorageTitle(kind));
            storage.Items.Add(radio);
        }
        storage.SelectionChanged += (_, _) => detail.Text = (storage.SelectedItem as RadioButton)?.Tag is FileStorage kind ? StorageDetail(kind) : string.Empty;
        storage.SelectedIndex = (int)initialStorage;

        var folder = new ComboBox { Header = "Folder", MinWidth = 260 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folder, "Folder");
        folder.Items.Add(new ComboBoxItem { Content = "Files (unfiled)", Tag = FileHubs.Folder });
        foreach (var path in (folders ?? []).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            folder.Items.Add(new ComboBoxItem { Content = path.Replace("/", " › ", StringComparison.Ordinal), Tag = path });
        }
        folder.SelectedItem = folder.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == defaultFolder) ?? folder.Items[0];

        var panel = new StackPanel { Spacing = 12, MinWidth = 460 };
        panel.Children.Add(LinkUi.Caption("Keep your notes beside a document. Replacing its connection keeps the note’s content."));
        panel.Children.Add(chooser);
        panel.Children.Add(storage);
        panel.Children.Add(detail);
        if (notePath is null)
        {
            panel.Children.Add(title);
            panel.Children.Add(folder);
        }
        if (locationIssue is not null) panel.Children.Add(LinkUi.Caption(locationIssue));
        panel.Children.Add(error);

        dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = notePath is null ? "Add document" : original is null ? "Link document" : "Replace document",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Save document",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        if (initialSource is not null) Select(initialSource);
        string? saved = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (source is not { } file) throw new NoteOperationException("Choose a document first.");
                var kind = (storage.SelectedItem as RadioButton)?.Tag is FileStorage picked ? picked : FileStorage.Copy;
                var name = title.Text;
                var target = (folder.SelectedItem as ComboBoxItem)?.Tag as string ?? FileHubs.Folder;
                saved = await Task.Run(() => Save(root, mappings, notePath, expectedContent, original, file, kind, name, target, locations, locationIssue));
            }
            catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                error.Text = failure.Message;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? saved : null;
    }

    /// <summary><c>saveFileHub</c>. A second note for one physical file is
    /// never created: adding a document that already has a note returns that note.</summary>
    internal static string Save(string root, FileMappings mappings, string? notePath, string? expectedContent, FileHub? original, string source, FileStorage storage,
        string title, string folder, FileLocations? locations, string? locationIssue)
    {
        if (FileHubs.FindExisting(root, mappings, source, notePath) is { } existing)
        {
            if (notePath is null) return existing.Path;
            throw new NoteOperationException("This document already has a note: " + existing.Title);
        }
        var id = Guid.NewGuid().ToString("D");
        FileHub reference;
        if (storage == FileStorage.Copy)
        {
            reference = new FileHub(id, Path.GetFileName(source), FileHubKind.Local);
        }
        else
        {
            if (locations is null) throw new NoteOperationException(locationIssue ?? "Reload file locations before connecting an original.");
            reference = mappings.Reference(source, id, locations.Locations);
        }
        var plan = FileHubs.Prepare(root, new FileHubRequest
        {
            NotePath = notePath,
            ExpectedContent = expectedContent,
            Original = original,
            Reference = reference,
            Title = title,
            Folder = folder,
            SourcePath = source,
            Storage = storage,
            Locations = locations,
        });
        if (storage != FileStorage.Copy && reference.Kind == FileHubKind.Local) mappings.Locate(id, source);
        FileHubs.Apply(root, plan);
        return plan.NotePath;
    }
}
