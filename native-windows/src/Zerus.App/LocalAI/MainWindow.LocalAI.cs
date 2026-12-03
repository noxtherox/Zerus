using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.App.LocalAI;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.LocalAI;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>The on-device AI actions (macOS <c>LocalAIActionKind</c>).</summary>
internal enum LocalAIKind
{
    Summarize,
    Rewrite,
    Append,
    Edit,
    Properties,
    Create,
}

/// <summary>
/// On-device AI in the main window (macOS MacLocalAIMenu,
/// MacLocalAIActionView and MacLocalAskView): the sparkles menu in the note
/// header, Ask Your Notes (Ctrl+J, or Ctrl+Enter in Search Everything),
/// and the review-first actions on the open note. Everything is offered
/// only when <see cref="OnDeviceAI.Check"/> reports the model ready;
/// otherwise the menu shows why, like the Mac.
/// </summary>
public sealed partial class MainWindow
{
    private bool _localAIOpen;

    private static string AITitle(LocalAIKind kind) => kind switch
    {
        LocalAIKind.Summarize => "Summarize Note",
        LocalAIKind.Rewrite => "Rewrite Selection",
        LocalAIKind.Append => "Add to Note",
        LocalAIKind.Edit => "Edit Note",
        LocalAIKind.Properties => "Change Properties",
        _ => "New Note",
    };

    private static string AIPrompt(LocalAIKind kind) => kind switch
    {
        LocalAIKind.Rewrite => "How should the selection change?",
        LocalAIKind.Append => "What should be added at the end?",
        LocalAIKind.Edit => "What should change in this note?",
        LocalAIKind.Properties => "Which properties should change?",
        LocalAIKind.Create => "What should the new note contain?",
        _ => string.Empty,
    };

    private static string[] AIPresets(LocalAIKind kind) => kind switch
    {
        LocalAIKind.Rewrite => ["Fix spelling and grammar", "Make it shorter", "Make it clearer", "Turn into a bulleted list", "Translate to English"],
        LocalAIKind.Append => ["Add a short summary", "Add a list of action items"],
        LocalAIKind.Edit => ["Mark completed tasks as done", "Fix spelling and grammar"],
        LocalAIKind.Properties => ["Add a tag for the main topic"],
        _ => [],
    };

    private void InitializeLocalAI()
    {
        if (Content is UIElement root)
        {
            var ask = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = VirtualKey.J };
            ask.Invoked += (_, args) =>
            {
                args.Handled = true;
                // Like the Mac (ZerusMacApp "Ask Your Notes", Cmd+J): Search
                // Everything, which offers the Ask row when on-device AI is ready.
                OpenSearch();
            };
            root.KeyboardAccelerators.Add(ask);
        }
        // The header grid is known only once the note header has loaded.
        NoteMenuButton.Loaded += AddLocalAIButton;
        StartLocalAIIndexing();
    }

    private void AddLocalAIButton(object sender, RoutedEventArgs e)
    {
        NoteMenuButton.Loaded -= AddLocalAIButton;
        if (VisualTreeHelper.GetParent(NoteMenuButton) is not Grid header) return;
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var button = new Button
        {
            Padding = new Thickness(8, 4, 8, 4),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 14 },
        };
        ToolTipService.SetToolTip(button, "On-device AI");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "On-device AI");
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillLocalAIMenu(menu);
        button.Flyout = menu;
        Grid.SetColumn(button, header.ColumnDefinitions.Count - 1);
        header.Children.Add(button);
    }

    private void FillLocalAIMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        MenuFlyoutItem Item(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        var (state, limitation) = OnDeviceAI.Check();
        if (_library is null)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "Open a vault to use on-device AI.", IsEnabled = false });
        }
        else if (state == OnDeviceAIState.Ready)
        {
            Item("Ask Your Notes…", "", () => OpenSearch()).KeyboardAcceleratorTextOverride = "Ctrl+J";
            if (_session is not null)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                Item(AITitle(LocalAIKind.Summarize), "", () => LinkUi.Fire(RunLocalAIAsync(LocalAIKind.Summarize)));
                foreach (var (kind, glyph) in new[] { (LocalAIKind.Rewrite, ""), (LocalAIKind.Edit, ""), (LocalAIKind.Append, ""), (LocalAIKind.Properties, "") })
                {
                    Item(AITitle(kind) + "…", glyph, () => LinkUi.Fire(RunLocalAIAsync(kind)));
                }
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            Item("New Note with AI…", "", () => LinkUi.Fire(RunLocalAIAsync(LocalAIKind.Create)));
        }
        else
        {
            var reason = new MenuFlyoutItem { Text = limitation ?? "On-device AI isn't set up.", IsEnabled = false };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reason, limitation ?? "On-device AI isn't set up.");
            menu.Items.Add(reason);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("On-device AI Settings…", "", () => SettingsWindow.ShowPage("On-device AI"));
    }

    /// <summary>Ctrl+J and Ctrl+Enter in search: Ask, or say why it isn't available.</summary>
    private void AskOrExplain(string question)
    {
        if (_library is null) return;
        var (state, limitation) = OnDeviceAI.Check();
        if (state == OnDeviceAIState.Ready) LinkUi.Fire(AskNotesAsync(question));
        else ShowStatus(InfoBarSeverity.Informational, "On-device AI", limitation ?? "On-device AI isn't set up.");
    }

    // ---- Actions on the open note ----

    private async Task RunLocalAIAsync(LocalAIKind kind, string instruction = "", bool autoRun = false)
    {
        if (_library is not { } library || _localAIOpen || Content.XamlRoot is null) return;
        var session = _session;
        // MacLocalAIRequest: the editor body (Markdown without front matter) for
        // the text actions, the whole note for context and properties.
        string content = string.Empty, markdown = string.Empty, selection = string.Empty;
        if (session is not null)
        {
            await session.SaveAsync();
            if (!ReferenceEquals(session, _session) || session.State is SaveState.Conflict or SaveState.Failed)
            {
                ShowStatus(InfoBarSeverity.Error, AITitle(kind), "Save or reload your changes first. " + session.LastError);
                return;
            }
            content = session.Document.Serialize();
            markdown = session.Document.Body;
            selection = Editor.LastSelectedText;
        }
        else if (kind != LocalAIKind.Create)
        {
            ShowStatus(InfoBarSeverity.Informational, AITitle(kind), "Open a note first.");
            return;
        }
        // MacLocalAIActionView.create: the open note's folder (the vault root for a root note).
        string? folder = session is { IsExternal: false } open
            ? open.RelativePath.Contains('/', StringComparison.Ordinal) ? open.RelativePath[..open.RelativePath.LastIndexOf('/')] : string.Empty
            : null;
        if (kind == LocalAIKind.Rewrite)
        {
            if (LocalAIActions.RewriteIssue(selection, markdown) is { } issue)
            {
                ShowStatus(InfoBarSeverity.Informational, AITitle(kind), issue);
                return;
            }
        }

        var pipelines = new LocalAIPipelines(OnDeviceAI.Model());
        var body = new StackPanel { Spacing = 10, MinWidth = 520 };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = AITitle(kind),
            Content = new ScrollViewer { Content = body, MaxHeight = 520 },
            RequestedTheme = (Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dialog, AITitle(kind));
        Action? primary = null, secondary = null, close = null;
        CancellationTokenSource? work = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            primary?.Invoke();
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            secondary?.Invoke();
        };
        dialog.CloseButtonClick += (_, _) =>
        {
            work?.Cancel();
            close?.Invoke();
        };
        var useReference = new CheckBox { Content = "Use the open note as reference", IsChecked = true };
        var box = new TextBox { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, PlaceholderText = "Instruction", Text = instruction };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Instruction");

        void Buttons(string? first, Action? onFirst, string? second, Action? onSecond, string closing, Action? onClose = null)
        {
            dialog.PrimaryButtonText = first ?? string.Empty;
            dialog.SecondaryButtonText = second ?? string.Empty;
            dialog.CloseButtonText = closing;
            dialog.DefaultButton = first is null ? ContentDialogButton.Close : ContentDialogButton.Primary;
            primary = onFirst;
            secondary = onSecond;
            close = onClose;
        }

        void Caption(string text, bool warning = false)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Opacity = warning ? 1 : 0.75 };
            if (warning) block.Foreground = CautionBrush();
            body.Children.Add(block);
        }

        void Input()
        {
            body.Children.Clear();
            Caption("On this PC");
            if (kind == LocalAIKind.Rewrite)
            {
                body.Children.Add(new Border
                {
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(6),
                    Background = BlockRow.Brush("CardBackgroundFillColorSecondaryBrush"),
                    Child = new TextBlock { Text = selection, MaxLines = 4, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis },
                });
            }
            body.Children.Add(new TextBlock { Text = AIPrompt(kind), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            body.Children.Add(box);
            if (AIPresets(kind) is { Length: > 0 } presets)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                foreach (var preset in presets)
                {
                    var chip = new Button { Content = preset, FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
                    chip.Click += (_, _) =>
                    {
                        box.Text = preset;
                        Run();
                    };
                    row.Children.Add(chip);
                }
                body.Children.Add(new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            }
            if (kind == LocalAIKind.Create && session is not null) body.Children.Add(useReference);
            Buttons("Run", Run, null, null, "Cancel");
        }

        void Running(string message)
        {
            body.Children.Clear();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, MinHeight = 80 };
            row.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
            row.Children.Add(new TextBlock { Text = message, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 });
            body.Children.Add(row);
            Buttons(null, null, null, null, "Cancel");
        }

        void Failed(string message)
        {
            body.Children.Clear();
            Caption(message, warning: true);
            Buttons("Try Again", Input, null, null, "Close");
        }

        void Review(string after)
        {
            body.Children.Clear();
            Caption("Review the change. Apply puts it in the note; Ctrl+Z undoes it.");
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var (index, header, text) in new[] { (0, "Before", markdown), (1, "After", after) })
            {
                var view = new TextBox { Header = header, AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 300 };
                view.Text = text; // after AcceptsReturn, or the TextBox keeps only the first line
                ScrollViewer.SetVerticalScrollBarVisibility(view, ScrollBarVisibility.Auto);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(view, header);
                Grid.SetColumn(view, index);
                grid.Children.Add(view);
            }
            body.Children.Add(grid);
            // Only the body changes; the front matter is kept byte for byte.
            Buttons("Apply", () => LinkUi.Fire(ApplyAsync(LocalAIActions.WithBody(content, after), "Changes saved.")), "Try Again", Run, "Discard");
        }

        async Task ApplyAsync(string after, string done)
        {
            if (session is null) return;
            // Text edits go into the open editor as one Ctrl+Z step ("AI Edit"),
            // like the Mac; property changes (frontmatter) are written to the file.
            if (kind != LocalAIKind.Properties && ReferenceEquals(session, _session) && Editor.ReplaceWithAIEdit(content, after))
            {
                await session.SaveAsync();
                UpdateSaveStatus();
                dialog.Hide();
                ShowStatus(InfoBarSeverity.Success, AITitle(kind), "Changes applied. Press Ctrl+Z to undo them.");
                return;
            }
            Running("Saving…");
            var issue = await WriteLocalAIAsync(session, library, content, after);
            if (issue is not null)
            {
                Failed(issue);
                return;
            }
            body.Children.Clear();
            Caption(done);
            Buttons("Undo", () => LinkUi.Fire(UndoAsync(after)), null, null, "Done");
        }

        async Task UndoAsync(string after)
        {
            if (session is null) return;
            var issue = await WriteLocalAIAsync(session, library, after, content);
            if (issue is null) dialog.Hide();
            else Failed(issue);
        }

        void Run()
        {
            var text = box.Text.Trim();
            if (kind != LocalAIKind.Summarize && text.Length == 0) return;
            work?.Cancel();
            work = new CancellationTokenSource();
            var token = work.Token;
            Running(kind == LocalAIKind.Summarize ? "Summarizing…" : "Thinking…");
            LinkUi.Fire(RunAsync(text, token));
        }

        async Task RunAsync(string text, CancellationToken token)
        {
            try
            {
                switch (kind)
                {
                    case LocalAIKind.Summarize:
                        var summary = await pipelines.SummarizeAsync(markdown, cancellation: token);
                        body.Children.Clear();
                        body.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        Buttons("Add to Note…", () => Review(LocalAIPipelines.Appending("## Summary\n\n" + summary, markdown)), "Copy", () =>
                        {
                            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                            package.SetText(summary);
                            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                        }, "Done");
                        break;
                    case LocalAIKind.Rewrite:
                        var rewritten = await pipelines.RewriteAsync(selection, content, text, token);
                        Review(LocalAIActions.Rewritten(markdown, selection, rewritten));
                        break;
                    case LocalAIKind.Append:
                        Review(LocalAIPipelines.Appending(await pipelines.AppendAsync(content, text, token), markdown));
                        break;
                    case LocalAIKind.Edit:
                        Review((await pipelines.EditAsync(markdown, text, token)).Result);
                        break;
                    case LocalAIKind.Properties:
                        var before = LocalAIPipelines.Properties(content);
                        var ops = (await pipelines.PropertiesAsync(before, text, token)).Where(op => !op.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (ops.Count == 0) throw LocalAIException.InvalidOutput();
                        var after = LocalAIPipelines.Applying(ops, before);
                        body.Children.Clear();
                        foreach (var key in ops.Select(op => op.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                        {
                            var line = key + ": " + (before.TryGetValue(key, out var old) ? old.Display : "—") + " → " + (after.TryGetValue(key, out var value) ? value.Display : "removed");
                            body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        }
                        Buttons("Apply", () =>
                        {
                            try
                            {
                                // Typed by the note's property definitions (MacWorkspace.applyLocalAIProperties).
                                LinkUi.Fire(ApplyAsync(LocalAIPipelines.ApplyProperties(content, ops, PropertyDefinitions(library.Root, session!.RelativePath)), "Properties updated."));
                            }
                            catch (NoteOperationException error)
                            {
                                Failed(error.Message);
                            }
                        }, "Try Again", Run, "Discard");
                        break;
                    case LocalAIKind.Create:
                        var (title, noteBody) = await pipelines.CreateAsync(text, useReference.IsChecked == true && content.Length > 0 ? content : null, token);
                        body.Children.Clear();
                        body.Children.Add(new TextBlock { Text = title.Length == 0 ? "Untitled" : title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
                        body.Children.Add(new TextBlock { Text = noteBody, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        Buttons("Create Note", () =>
                        {
                            dialog.Hide();
                            LinkUi.Fire(CreateLocalAINoteAsync(library, title, noteBody, folder));
                        }, "Try Again", Run, "Discard");
                        break;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (LocalAIException error)
            {
                if (!token.IsCancellationRequested) Failed(error.Message);
            }
        }

        Input();
        _localAIOpen = true;
        try
        {
            var showing = dialog.ShowAsync();
            if (kind == LocalAIKind.Summarize || autoRun) Run();
            await showing;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is open in this window.
        }
        finally
        {
            _localAIOpen = false;
            work?.Cancel();
        }
    }

    /// <summary>Writes the reviewed text when the note still holds <paramref name="expected"/>, then reloads it.</summary>
    private async Task<string?> WriteLocalAIAsync(NoteSession session, VaultLibrary library, string expected, string replacement)
    {
        await session.SaveAsync();
        try
        {
            var path = session.AbsolutePath;
            var revision = session.Revision;
            var changed = await Task.Run(() =>
            {
                if (VaultFiles.ReadText(path) != expected) return true;
                NoteEdit.AtomicWrite(path, replacement, revision);
                return false;
            });
            if (changed) return "The note changed since the request. Try again.";
            await session.ReloadAsync();
            if (ReferenceEquals(session, _session))
            {
                Editor.Reload();
                UpdateSaveStatus();
            }
            NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
            return null;
        }
        catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
        {
            return error is EditException { Kind: EditErrorKind.Conflict } ? "The note changed outside Zerus. Try again." : error.Message;
        }
    }

    /// <summary>The note's effective property definitions; none when they can't be read (the Mac's <c>try?</c>).</summary>
    private static List<PropertyDefinition> PropertyDefinitions(string root, string notePath)
    {
        try
        {
            return PropertyEditing.Definitions(root, notePath);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>MacWorkspace.createLocalAINote: creates the reviewed note in
    /// <paramref name="folder"/> (the open note's folder), or with no note open
    /// in the selected or default folder, then writes the body after the
    /// template's <c># Title</c> without repeating that heading, and opens it.</summary>
    private async Task CreateLocalAINoteAsync(VaultLibrary library, string title, string body, string? folder)
    {
        var selected = FolderList.SelectedItem as FolderItem;
        folder ??= selected is { Kind: CollectionKind.Folder, Path: { } path } ? path : NoteOperations.DefaultNoteFolder(library.Root);
        try
        {
            var created = await Task.Run(() =>
            {
                var relative = NoteOperations.CreateNote(library.Root, folder, title.Trim().Length == 0 ? NoteOperations.DefaultTitle : title.Trim());
                var full = Path.Combine(library.Root, relative.Replace('/', Path.DirectorySeparatorChar));
                var initial = VaultFiles.ReadText(full);
                var noteTitle = Vault.FromContent(library.Root, relative, initial, 0).Title;
                NoteEdit.AtomicWrite(full, LocalAIActions.NewNoteContent(initial, body, noteTitle), Metadata.ContentRevision(initial));
                return relative;
            });
            library.Replace(Vault.ReadNote(library.Root, created));
            RefreshSidebar(selected?.Kind is CollectionKind.Folder or CollectionKind.All ? null : "All");
            SearchBox.Text = string.Empty;
            await SelectAndOpenAsync(created);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create a note", error.Message);
        }
    }

    // ---- Ask Your Notes ----

    /// <summary>The "Ask your notes: “…”" row in Search Everything.</summary>
    private sealed class AskRow;

    private void AddAskRow(string query)
    {
        if (query.Trim().Length == 0 || !OnDeviceAI.CanGenerateCached) return;
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 8, 2, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = "", FontSize = 14, Foreground = BlockRow.Brush("AccentTextFillColorPrimaryBrush") });
        var label = new TextBlock { Text = "Ask your notes: “" + query.Trim() + "”", TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var key = new TextBlock { Text = "Ctrl+Enter", Opacity = 0.6, FontSize = 12 };
        Grid.SetColumn(key, 2);
        row.Children.Add(key);
        var item = new ListViewItem { Content = row, Tag = new AskRow() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, label.Text);
        SearchResults.Items.Add(item);
    }

    private void AskFromSearch()
    {
        var query = SearchQuery.Text.Trim();
        if (query.Length == 0) return;
        CloseSearch();
        AskOrExplain(query);
    }

    /// <summary>Keyword fallback for Ask when the vault index finds nothing:
    /// the notes most relevant to <paramref name="question"/>, trimmed to fit the model.</summary>
    private List<LocalAIAskSource> AskSources(VaultLibrary library, string question)
    {
        if (_searchIndexStale || _searchIndexedRoot != library.Root) _search.Rebuild(library.All);
        // Search matches every word, so a natural question finds little: rank
        // notes by the whole question and by each meaningful word in it.
        var filters = new SearchFilters { Kind = Zerus.Core.Search.SearchKind.Notes };
        var scores = new Dictionary<string, int>(StringComparer.Ordinal);
        var words = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new string(word.Where(char.IsLetterOrDigit).ToArray()))
            .Where(word => word.Length >= 3 && !AskStopWords.Contains(word))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12);
        foreach (var (query, weight) in words.Select(word => (word, 1)).Prepend((question, 3)))
        {
            foreach (var hit in _search.Search(query, filters, null, limit: 8).Hits)
            {
                scores[hit.Item.TargetId] = scores.GetValueOrDefault(hit.Item.TargetId) + weight * Math.Max(1, hit.Score);
            }
        }
        var sources = new List<LocalAIAskSource>();
        foreach (var path in scores.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key).Take(4))
        {
            var note = library.Find(path);
            if (note is null) continue;
            var text = note.Content.Length > 1500 ? note.Content[..1500] : note.Content;
            sources.Add(new LocalAIAskSource(note.Title, note.Path, text));
        }
        return sources;
    }

    private static readonly HashSet<string> AskStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "was", "were", "what", "when", "where", "which", "who", "whom", "why", "how", "does", "did", "have", "has",
        "had", "this", "that", "these", "those", "with", "from", "about", "into", "your", "my", "our", "notes", "note", "any", "there", "is",
    };

    private async Task AskNotesAsync(string question)
    {
        if (_library is not { } library || _localAIOpen || Content.XamlRoot is null) return;
        var pipelines = new LocalAIPipelines(OnDeviceAI.Model());
        var turns = new StackPanel { Spacing = 14 };
        var box = new TextBox { PlaceholderText = "Ask a question about your notes", Text = question };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Question");
        var layout = new StackPanel { Spacing = 10, MinWidth = 520 };
        layout.Children.Add(new TextBlock { Text = "Answers come only from your notes, on this PC", Opacity = 0.75 });
        layout.Children.Add(new ScrollViewer { Content = turns, MaxHeight = 420 });
        layout.Children.Add(box);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Ask your notes",
            Content = layout,
            PrimaryButtonText = "Ask",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        using var work = new CancellationTokenSource();
        Action? handOff = null;
        // MacLocalAskView: earlier answered turns give a follow-up its context.
        var conversation = new List<(string Question, string? Answer)>();

        void Open(string path)
        {
            dialog.Hide();
            ActivateNotePath(path);
        }

        async Task AskAsync()
        {
            var text = box.Text.Trim();
            if (text.Length == 0 || conversation.Count >= LocalAIActions.MaxAskTurns) return;
            box.Text = string.Empty;
            box.PlaceholderText = "Ask a follow-up";
            var previous = LocalAIActions.AskPrevious(conversation);
            var index = conversation.Count;
            conversation.Add((text, null));
            var turn = new StackPanel { Spacing = 6 };
            turn.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
            var progress = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            progress.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
            var message = new TextBlock { Text = "Searching your notes…", Opacity = 0.75 };
            progress.Children.Add(message);
            turn.Children.Add(progress);
            turns.Children.Add(turn);
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                // LocalAIAsk.respond: follow-ups skip the router and stay questions.
                var sources = await AskSourcesAsync(library, LocalAIActions.AskRetrieval(text, previous), work.Token);
                var intent = previous.Count == 0 ? await pipelines.RouteAsync(text, work.Token) : LocalAIIntent.Ask;
                turn.Children.Remove(progress);
                switch (intent)
                {
                    case LocalAIIntent.Summarize when sources.Count > 0:
                        message.Text = "Summarizing…";
                        turn.Children.Add(progress);
                        var source = sources[0];
                        var summary = await pipelines.SummarizeAsync(library.Find(source.Path) is { } found ? LocalAIActions.Body(found.Content) : source.Content, cancellation: work.Token);
                        turn.Children.Remove(progress);
                        turn.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        turn.Children.Add(SourceButton(source.Id, source.Path, Open));
                        break;
                    case LocalAIIntent.Edit:
                        turn.Children.Add(new TextBlock { Text = "Which note should change?", Opacity = 0.75 });
                        foreach (var candidate in sources.Take(3))
                        {
                            var choose = new Button { Content = candidate.Id };
                            choose.Click += (_, _) =>
                            {
                                handOff = () => LinkUi.Fire(EditFromAskAsync(candidate.Path, text));
                                dialog.Hide();
                            };
                            turn.Children.Add(choose);
                        }
                        var create = new Button { Content = "Create a new note instead" };
                        create.Click += (_, _) =>
                        {
                            handOff = () => LinkUi.Fire(RunLocalAIAsync(LocalAIKind.Create, text, autoRun: true));
                            dialog.Hide();
                        };
                        turn.Children.Add(create);
                        break;
                    default:
                        if (sources.Count == 0)
                        {
                            turn.Children.Add(new TextBlock { Text = "No notes match this question. Try other words.", TextWrapping = TextWrapping.Wrap });
                            break;
                        }
                        message.Text = "Thinking…";
                        turn.Children.Add(progress);
                        var answer = await pipelines.AskAsync(LocalAIActions.AskQuestion(text, previous), sources, work.Token);
                        conversation[index] = (text, answer.Answer);
                        turn.Children.Remove(progress);
                        var reply = new TextBlock { Text = answer.Answer.Length == 0 ? "Your notes don't say." : answer.Answer, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reply, "Answer: " + reply.Text);
                        turn.Children.Add(reply);
                        if (!answer.Verified)
                        {
                            turn.Children.Add(new TextBlock { Text = "Check the cited notes: some quoted text wasn't found verbatim.", Foreground = CautionBrush(), TextWrapping = TextWrapping.Wrap });
                        }
                        foreach (var quote in answer.Evidence)
                        {
                            turn.Children.Add(new TextBlock { Text = "“" + quote + "”", Opacity = 0.75, FontStyle = Windows.UI.Text.FontStyle.Italic, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                        }
                        var cited = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                        foreach (var path in answer.Sources) cited.Children.Add(SourceButton(library.Find(path)?.Title ?? path, path, Open));
                        if (cited.Children.Count > 0) turn.Children.Add(cited);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (LocalAIException error)
            {
                turn.Children.Remove(progress);
                turn.Children.Add(new TextBlock { Text = error.Message, Foreground = CautionBrush(), TextWrapping = TextWrapping.Wrap });
            }
            finally
            {
                // MacLocalAskView disables the follow-up field after six turns.
                var more = conversation.Count < LocalAIActions.MaxAskTurns;
                dialog.IsPrimaryButtonEnabled = more;
                box.IsEnabled = more;
            }
        }

        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            LinkUi.Fire(AskAsync());
        };
        _localAIOpen = true;
        try
        {
            var showing = dialog.ShowAsync();
            if (question.Trim().Length > 0) LinkUi.Fire(AskAsync());
            await showing;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        finally
        {
            _localAIOpen = false;
            work.Cancel();
        }
        handOff?.Invoke();
    }

    /// <summary>Caution text that stays readable in the app's theme (the system caution brush follows Windows' theme).</summary>
    private SolidColorBrush CautionBrush() =>
        (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 252, 225, 0))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 157, 93, 0));

    private static Button SourceButton(string title, string path, Action<string> open)
    {
        var button = new Button { Content = title, FontSize = 12, Padding = new Thickness(8, 3, 8, 3) };
        ToolTipService.SetToolTip(button, path);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Open " + title);
        button.Click += (_, _) => open(path);
        return button;
    }

    /// <summary>An edit request from Ask: open the chosen note, then run Edit Note with the instruction.</summary>
    private async Task EditFromAskAsync(string path, string instruction)
    {
        ActivateNotePath(path);
        for (var wait = 0; wait < 150 && _session?.RelativePath != path; wait++) await Task.Delay(20);
        if (_session?.RelativePath == path) await RunLocalAIAsync(LocalAIKind.Edit, instruction, autoRun: true);
    }
}
