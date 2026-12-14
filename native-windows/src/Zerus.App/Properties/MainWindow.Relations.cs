using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Properties;
using Zerus.Core;
using Zerus.App.Models;
using Zerus.Core.Properties;

namespace Zerus.App;

/// <summary>
/// Paired relations in the inspector (macOS MacRelationEditor and
/// MacWorkspace <c>prepareRelationRemoval</c>/<c>undoRelationRemoval</c>):
/// the picker, removal with confirmation and Undo, and the vault-wide
/// hooks folder properties and relation repair use to save and reload
/// every window on the vault.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A removed relation target that Undo links again on both sides (MacRelationUndo).</summary>
    private sealed record RelationUndo(string Root, string SourcePath, string Relation, string TargetPath, string Title);

    private RelationUndo? _relationUndo;
    private bool _propertiesRegistered;

    private void RegisterPropertiesPeer()
    {
        if (_propertiesRegistered) return;
        _propertiesRegistered = true;
        PropertiesUi.Register(this, SaveForVaultChangeAsync, VaultFilesChangedAsync, root =>
        {
            if (_library?.Root == root) RefreshInspector();
        });
        Closed += (_, _) => PropertiesUi.Unregister(this);
        RunTestPropertiesAction();
    }

    /// <summary>Saves this window's open note when it belongs to <paramref name="root"/>.</summary>
    private async Task<bool> SaveForVaultChangeAsync(string root)
    {
        if (_library?.Root != root || _session is not { } session) return true;
        await session.SaveAsync();
        return session.State is not (SaveState.Conflict or SaveState.Failed);
    }

    /// <summary>Reloads notes changed by a reviewed vault change.</summary>
    private async Task VaultFilesChangedAsync(string root)
    {
        if (_library?.Root != root) return;
        await ReconcileAsync();
        RefreshInspector();
    }

    private async Task<bool> SaveBeforeRelationChangeAsync(VaultLibrary library)
    {
        if (await PropertiesUi.SaveAllAsync(library.Root)) return true;
        ShowStatus(InfoBarSeverity.Error, "Couldn't change the relation", "Save or reload your changes first.");
        return false;
    }

    private static async Task ApplyRelationPlanAsync(VaultLibrary library, RelationPlan plan)
    {
        await Task.Run(() => RelationSession.Apply(plan));
        await PropertiesUi.ChangedAsync(library.Root);
    }

    /// <summary>The relation picker (MacRelationEditor): find notes in the
    /// relation's target folder, choose them, review the notes both sides
    /// change, then save them together. Edits the open note, or the note at
    /// <paramref name="notePath"/> (a collection cell).</summary>
    private async Task EditRelationAsync(string name, string? notePath = null)
    {
        if (_library is not { } library || (notePath ?? _session?.RelativePath) is not { } path) return;
        if (!await SaveBeforeRelationChangeAsync(library)) return;
        RelationSession relation;
        try
        {
            relation = await Task.Run(() => RelationSession.Load(library.Root, path, name));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't open this relation", error.Message);
            return;
        }
        var (paths, unresolved) = relation.Selection();
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        var candidates = relation.Candidates();
        var multiple = relation.Definition.RelationMultiple;

        var panel = new StackPanel { Spacing = 8, MinWidth = 460 };
        panel.Children.Add(PropertiesUi.Caption("Both sides of this relation are saved together."));
        var query = new TextBox { PlaceholderText = "Find notes" };
        AutomationProperties.SetName(query, "Find notes");
        panel.Children.Add(query);
        var list = new StackPanel { Spacing = 2 };
        AutomationProperties.SetName(list, "Notes");
        panel.Children.Add(new ScrollViewer { Content = list, Height = 320, Padding = new Thickness(0, 0, 12, 0) });
        var more = PropertiesUi.Caption(string.Empty);
        panel.Children.Add(more);
        if (unresolved.Count > 0)
        {
            panel.Children.Add(PropertiesUi.Caption("Unresolved links are retained: " + string.Join(", ", unresolved.Order(StringComparer.Ordinal))));
        }
        var issue = PropertiesUi.Issue();
        panel.Children.Add(issue);
        var boxes = new List<CheckBox>();
        void Render()
        {
            list.Children.Clear();
            boxes.Clear();
            var text = query.Text.Trim();
            var shown = candidates.Where(note => text.Length == 0 || note.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(note => selected.Contains(note.Path))
                .ThenBy(note => note.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            foreach (var note in shown.Take(200))
            {
                var content = new StackPanel { Spacing = 0 };
                content.Children.Add(new TextBlock { Text = note.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                content.Children.Add(new TextBlock { Text = note.Folder.Length == 0 ? "Vault root" : note.Folder, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 });
                var box = new CheckBox { Content = content, IsChecked = selected.Contains(note.Path), Tag = note.Path };
                AutomationProperties.SetName(box, note.Title);
                box.Checked += (_, _) =>
                {
                    if (!multiple)
                    {
                        selected.Clear();
                        foreach (var other in boxes.Where(other => other != box)) other.IsChecked = false;
                    }
                    selected.Add(note.Path);
                };
                box.Unchecked += (_, _) => selected.Remove(note.Path);
                boxes.Add(box);
                list.Children.Add(box);
            }
            more.Text = shown.Count == 0 ? "No notes in this relation’s folder match." : shown.Count > 200 ? $"Showing 200 of {shown.Count} notes. Refine the search to find others." : string.Empty;
        }
        query.TextChanged += (_, _) => Render();
        Render();

        RelationPlan? plan = null;
        var dialog = Dialog(name, panel, "Review changes");
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                plan = relation.Plan(selected, unresolved);
            }
            catch (NoteOperationException error)
            {
                issue.Text = error.Message;
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || plan is null) return;
        if (!plan.HasChanges) return;
        var confirm = Dialog("Save paired links?", PropertiesUi.Caption("Updates these notes:\n" + string.Join("\n", plan.ChangedNotes)
            + (plan.UpdatesDefinitions ? "\n\nFolder definitions are updated to keep both directions synchronized." : string.Empty)), "Save paired links");
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await RunRelationChangeAsync(library, plan, "Couldn't save the relation");
    }

    private async Task RunRelationChangeAsync(VaultLibrary library, RelationPlan plan, string failure)
    {
        try
        {
            if (!await SaveBeforeRelationChangeAsync(library)) return;
            await ApplyRelationPlanAsync(library, plan);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
        {
            ShowStatus(InfoBarSeverity.Error, failure, error.Message);
        }
    }

    /// <summary>Removes one stored value after confirmation; the matching
    /// link back on the other note goes in the same change.</summary>
    private async Task RemoveRelationTargetAsync(string name, RelationTarget target)
    {
        if (_library is not { } library || _session is not { } session) return;
        if (!await SaveBeforeRelationChangeAsync(library)) return;
        var path = session.RelativePath;
        RelationPlan plan;
        string? removed;
        try
        {
            (plan, removed) = await Task.Run(() =>
            {
                var relation = RelationSession.Load(library.Root, path, name);
                var prepared = relation.PlanRemoval(target.Reference, out var unlinked);
                return (prepared, unlinked);
            });
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't remove the relation", error.Message);
            return;
        }
        var others = plan.ChangedNotes.Where(changed => changed != path && changed != removed).ToList();
        var message = removed is not null
            ? $"“{target.Title}” will be removed from {name}. The matching link back to this note on “{target.Title}” is removed too. Neither note is deleted, and you can undo this for both notes afterwards."
            : $"The unavailable link “{target.Title}” will be removed from {name}.";
        if (others.Count > 0) message += "\n\nThese notes are also updated to keep their paired links consistent:\n" + string.Join("\n", others);
        if (await Dialog("Remove relation?", PropertiesUi.Caption(message), "Remove").ShowAsync() != ContentDialogResult.Primary) return;
        await RunRelationChangeAsync(library, plan, "Couldn't remove the relation");
        _relationUndo = removed is null ? null : new RelationUndo(library.Root, path, name, removed, target.Title);
        RefreshInspector();
    }

    /// <summary>Links the removed note again on both sides (MacRelationUndoBanner).</summary>
    private async Task UndoRelationRemovalAsync()
    {
        if (_relationUndo is not { } undo || _library is not { } library || library.Root != undo.Root || _session?.RelativePath != undo.SourcePath)
        {
            _relationUndo = null;
            RefreshInspector();
            return;
        }
        if (!await SaveBeforeRelationChangeAsync(library)) return;
        try
        {
            var plan = await Task.Run(() => RelationSession.Load(library.Root, undo.SourcePath, undo.Relation).PlanAdding(undo.TargetPath, undo.Title));
            await ApplyRelationPlanAsync(library, plan);
            _relationUndo = null;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't link the note again", error.Message);
        }
        RefreshInspector();
    }

    /// <summary>The sidebar folder menu's "Folder properties…".</summary>
    private void ShowFolderProperties(string folder)
    {
        if (_library is not { } library) return;
        FolderPropertiesWindow.Show(library.Root, folder);
    }

    private ContentDialog Dialog(string title, UIElement content, string primary) => new()
    {
        XamlRoot = Content.XamlRoot,
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Primary,
        RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
    };

    /// <summary>Inspector "+ Add relation" (macOS <c>MacAddRelationView</c>):
    /// defines a folder-scoped relation for the open note's folder, reviews the
    /// schema change, and applies it atomically.</summary>
    private async Task AddInspectorRelationAsync(string notePath)
    {
        if (_library is not { } library || WindowBusy) return;
        if (NoteOperations.IsTrashed(notePath) || notePath.StartsWith(".zerus/", StringComparison.Ordinal)) return;
        var owner = notePath.Contains('/', StringComparison.Ordinal) ? notePath[..notePath.LastIndexOf('/')] : string.Empty;
        var ownerLabel = owner.Length == 0 ? "Vault root" : owner;
        var folders = library.FolderPaths();

        var name = new TextBox { Header = "Name", PlaceholderText = "Related notes", MinWidth = 380 };
        var target = new ComboBox { Header = "Target folder", HorizontalAlignment = HorizontalAlignment.Stretch };
        target.Items.Add(new ComboBoxItem { Content = "Any folder", Tag = string.Empty });
        foreach (var folder in folders) target.Items.Add(new ComboBoxItem { Content = folder.Replace("/", " › ", StringComparison.Ordinal), Tag = folder });
        target.SelectedIndex = 0;
        var multiple = new CheckBox { Content = "Allow multiple notes", IsChecked = false };
        var showInverse = new CheckBox { Content = "Show the inverse relation on linked notes", IsChecked = true };
        var issue = PropertiesUi.Issue();

        var form = new StackPanel { Spacing = 10, MinWidth = 420 };
        form.Children.Add(PropertiesUi.Caption($"Available to notes in {ownerLabel}."));
        form.Children.Add(name);
        form.Children.Add(target);
        form.Children.Add(multiple);
        form.Children.Add(showInverse);
        form.Children.Add(issue);

        SchemaReview? prepared = null;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Add relation",
            Content = form,
            PrimaryButtonText = "Review changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            issue.Text = string.Empty;
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                if (!ReferenceEquals(_library, library))
                {
                    throw new NoteOperationException("The vault changed. Reopen Add relation.");
                }
                if (!await PropertiesUi.SaveAllAsync(library.Root))
                {
                    throw new NoteOperationException("Save open changes before adding a relation.");
                }
                var targetFolder = (target.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
                var relName = name.Text;
                var relMultiple = multiple.IsChecked == true;
                var relShowInverse = showInverse.IsChecked == true;
                prepared = await Task.Run(() =>
                {
                    var snapshot = SchemaSnapshot.Load(library.Root);
                    return SchemaMaintenance.PrepareInspectorRelation(snapshot, notePath, relName, targetFolder, relMultiple, relShowInverse);
                });
                args.Cancel = false;
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException or System.Text.Json.JsonException)
            {
                issue.Text = error.Message;
                dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
            }
            finally
            {
                deferral.Complete();
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || prepared is not { } review) return;

        var reviewIssue = PropertiesUi.Issue();
        var reviewPanel = new StackPanel { Spacing = 10, MinWidth = 460 };
        reviewPanel.Children.Add(PropertiesUi.Caption("Review folder definitions before applying. Paired relations are updated together."));
        reviewPanel.Children.Add(new ScrollViewer { Content = PropertiesUi.ReviewPanel(review, "No definition changes.", "Notes with value changes"), MaxHeight = 320, Padding = new Thickness(0, 0, 12, 0) });
        reviewPanel.Children.Add(reviewIssue);
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = review.Title,
            Content = reviewPanel,
            PrimaryButtonText = "Apply reviewed changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = review.HasChanges,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        confirm.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            reviewIssue.Text = string.Empty;
            confirm.IsPrimaryButtonEnabled = false;
            try
            {
                if (!ReferenceEquals(_library, library))
                {
                    throw new NoteOperationException("The vault changed. Reopen Add relation.");
                }
                if (!await PropertiesUi.SaveAllAsync(library.Root))
                {
                    throw new NoteOperationException("Save or resolve open drafts and finish other vault changes before applying these changes.");
                }
                var drafts = Recovery.NoteDraftQueue.Store;
                await Task.Run(() =>
                {
                    Recovery.NoteDraftQueue.Flush();
                    SchemaMaintenance.Apply(review, drafts);
                });
                await PropertiesUi.ChangedAsync(library.Root);
                args.Cancel = false;
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
            {
                reviewIssue.Text = error.Message;
                confirm.IsPrimaryButtonEnabled = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await confirm.ShowAsync();
    }

    /// <summary>
    /// UI tests (<c>ZERUS_AUTOMATION=1</c>): <c>ZERUS_TEST_PROPERTIES</c> runs
    /// one action once the vault and note are open, without synthesized input:
    /// <c>folder-properties:&lt;folder&gt;</c> opens Folder properties;
    /// <c>folder-review:&lt;folder&gt;|&lt;name&gt;|&lt;type&gt;|&lt;choices,…&gt;|&lt;target&gt;|&lt;edited&gt;</c>
    /// also fills its form (editing an existing definition when given) and opens the review;
    /// <c>relation-link:&lt;name&gt;|&lt;path&gt;</c> links a note through the
    /// paired planner; <c>relation-unlink:&lt;name&gt;</c> removes the first
    /// value (with Undo offered); <c>relation-picker:&lt;name&gt;</c> opens the picker;
    /// <c>settings:&lt;page&gt;</c> opens Settings on a page (Properties pane, Maintenance).
    /// </summary>
    private void RunTestPropertiesAction()
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_PROPERTIES") is not { Length: > 0 } request) return;
        var colon = request.IndexOf(':', StringComparison.Ordinal);
        var (action, argument) = colon < 0 ? (request, string.Empty) : (request[..colon], request[(colon + 1)..]);
        var parts = argument.Split('|');
        async Task RunAsync()
        {
            for (var tries = 0; tries < 100 && (_library is null || _session is null); tries++) await Task.Delay(100);
            if (_library is not { } library) return;
            try
            {
                switch (action)
                {
                    case "folder-properties":
                        ShowFolderProperties(argument);
                        break;
                    case "folder-review":
                        var window = FolderPropertiesWindow.Show(library.Root, parts[0]);
                        var kind = Enum.TryParse<PropertyType>(parts.ElementAtOrDefault(2) ?? "Text", ignoreCase: true, out var parsed) ? parsed : PropertyType.Text;
                        await window.TestReviewAsync(parts.ElementAtOrDefault(5) is { Length: > 0 } selected ? selected : null, parts.ElementAtOrDefault(1) ?? "Stage", kind,
                            (parts.ElementAtOrDefault(3) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries), multiple: false, target: parts.ElementAtOrDefault(4) ?? string.Empty);
                        break;
                    case "relation-link" when _session is { } session:
                        var relation = RelationSession.Load(library.Root, session.RelativePath, parts[0]);
                        var current = relation.Selection();
                        await RunRelationChangeAsync(library, relation.Plan(current.Paths.Append(parts[1]), current.Unresolved), "Couldn't save the relation");
                        break;
                    case "relation-unlink" when _session is { } session:
                        var first = RelationSession.Load(library.Root, session.RelativePath, parts[0]).Targets() is { Count: > 0 } targets ? targets[0] : null;
                        if (first is null) break;
                        var plan = RelationSession.Load(library.Root, session.RelativePath, parts[0]).PlanRemoval(first.Reference, out var removed);
                        await RunRelationChangeAsync(library, plan, "Couldn't remove the relation");
                        _relationUndo = removed is null ? null : new RelationUndo(library.Root, session.RelativePath, parts[0], removed, first.Title);
                        RefreshInspector();
                        break;
                    case "settings":
                        Settings_Click(this, new RoutedEventArgs());
                        SettingsWindow.ShowSinglePage(argument);
                        break;
                    case "relation-picker":
                        await EditRelationAsync(parts[0]);
                        break;
                }
            }
            catch (Exception error) when (error is NoteOperationException or IOException or VaultException)
            {
                ShowStatus(InfoBarSeverity.Error, "Test action failed", error.Message);
            }
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => _ = RunAsync());
    }
}
