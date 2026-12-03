using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The code sheet (MacBlockEditors MacCodeEditor): one "Code block" sheet
/// with the language (an editable list of the highlighted languages) and the
/// code, Copy code, and Save code, which replaces both as one undo step. The
/// code can also be edited in place in the block. Insert code block opens the
/// same sheet empty (MacBlockMenu "Insert code block").
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>Languages with syntax colours (CodeHighlight), offered in the sheet's picker.</summary>
    private static readonly string[] CodeLanguages =
        ["bash", "css", "html", "java", "javascript", "json", "markdown", "python", "rust", "shell", "sql", "swift", "typescript", "xml", "yaml"];

    /// <summary>The code block's menu: Edit Code…, Copy Code, Turn into Text.</summary>
    internal MenuFlyout CodeMenu(BlockRow row)
    {
        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = "Edit Code…" };
        edit.Click += async (_, _) => await EditCodeAsync(row);
        menu.Items.Add(edit);
        var copy = new MenuFlyoutItem { Text = "Copy Code" };
        copy.Click += (_, _) => CopyCode(row.Block.Text);
        menu.Items.Add(copy);
        menu.Items.Add(new MenuFlyoutSeparator());
        var text = new MenuFlyoutItem { Text = "Turn Code Block into Text" };
        text.Click += (_, _) =>
        {
            row.BeginEdit(0);
            Command("codeToText");
        };
        menu.Items.Add(text);
        return menu;
    }

    /// <summary>The "Code block" sheet: language and code, saved together.</summary>
    internal async Task EditCodeAsync(BlockRow row)
    {
        var index = IndexOf(row);
        if (index < 0 || Blocks[index].Kind != BlockKind.Code || _session is not { } session || XamlRoot is null) return;
        row.EndEdit();
        var original = Blocks[index].Source;
        var saved = false;
        await ShowCodeSheetAsync(CodeInfoAt(index), Blocks[index].Text, (name, text) =>
        {
            var at = IndexOf(row);
            if (at < 0 || !ReferenceEquals(session, _session) || Blocks[at].Kind != BlockKind.Code || Blocks[at].Source != original)
            {
                return "The code block changed. Close this sheet and open it again.";
            }
            if (text == Blocks[at].Text && name == CodeInfoAt(at) && Blocks[at].ClosingFence is not null) return null;
            Record(ChangeKind.Structure, new CaretTarget(at, 0));
            if (!Document.ReplaceCode(at, text, name)) return "This code block couldn't be saved with that language.";
            saved = true;
            return null;
        });
        if (!saved || !ReferenceEquals(session, _session)) return;
        session.MarkChanged();
        // The block is replaced (a new fence or indented code made fenced).
        Sync();
    }

    /// <summary>Insert code block (MacBlockMenu, MacCodeRequest without a
    /// range): the empty sheet; Save code inserts a fenced block with the
    /// language after the caret's block, or in source at the selection.</summary>
    private async Task InsertCodeAsync()
    {
        if (_session is not { } session || XamlRoot is null) return;
        var source = _sourceMode;
        var index = CommandIndex();
        var caret = _lastCaret;
        var box = source ? SourceBox : null;
        var (start, length) = source ? (_source.SelectionStart, _source.SelectionLength) : (0, 0);
        string? inserted = null;
        await ShowCodeSheetAsync(string.Empty, string.Empty, (name, text) =>
        {
            if (!ReferenceEquals(session, _session) || source != _sourceMode || (source && SourceBox != box))
            {
                return "The note changed. Copy your code, close this sheet and insert the block again.";
            }
            if (!Models.AppSettings.Current.CodeBlocks)
            {
                return "Code block creation was turned off. Your code stays here; copy it or enable code blocks and try again.";
            }
            inserted = CodeFence.Markdown(text, name);
            return null;
        });
        if (inserted is null || !ReferenceEquals(session, _session)) return;
        if (source)
        {
            ApplySourceEdit(SourceText.InsertBlock(box!, start, length, inserted, SourceText.CardRanges(Document, FullSource)));
            return;
        }
        if (caret is { } remembered) _lastCaret = remembered;
        if (Blocks.Count == 0) return;
        index = Math.Clamp(index, 0, Blocks.Count - 1);
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        AfterStructuralEdit(Document.InsertBlocks(index, inserted));
    }

    /// <summary>Shows the sheet; <paramref name="save"/> gets the language and
    /// code and returns a problem to show (the sheet stays open) or null.</summary>
    private async Task ShowCodeSheetAsync(string languageText, string codeText, Func<string, string, string?> save)
    {
        // An AutoSuggestBox, not an editable ComboBox: the list suggests the
        // highlighted languages without replacing what is typed ("js" stays "js").
        var language = new AutoSuggestBox
        {
            Header = "Language (optional)",
            PlaceholderText = "Language (optional)",
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
            Text = languageText,
        };
        language.TextChanged += (sender, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var typed = sender.Text.Trim();
            sender.ItemsSource = new Zerus.App.Models.BindableItems(CodeLanguages
                .Where(name => typed.Length == 0 || name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                .Cast<object>()
                .ToList());
        };
        language.GotFocus += (_, _) =>
        {
            if (language.Text.Length == 0) language.ItemsSource = new Zerus.App.Models.BindableItems(CodeLanguages.Cast<object>().ToList());
        };
        language.SuggestionChosen += (sender, args) => sender.Text = args.SelectedItem as string ?? sender.Text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(language, "Language");
        var code = new TextBox
        {
            Header = "Code",
            // Before Text: a single-line TextBox keeps only the first line.
            AcceptsReturn = true,
            // TextBox lines end in CR.
            Text = codeText.Replace('\n', '\r'),
            TextWrapping = TextWrapping.NoWrap,
            IsSpellCheckEnabled = false,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
            Height = 300,
            Width = 640,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(code, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(code, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(code, "Code");
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(language);
        panel.Children.Add(code);
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Code block",
            Content = panel,
            PrimaryButtonText = "Save code",
            SecondaryButtonText = "Copy code",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = EditorStyle.Dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        // Wider than the default dialog, like the Mac's 720-point sheet.
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        dialog.SecondaryButtonClick += (_, args) =>
        {
            // Copy code keeps the sheet open.
            args.Cancel = true;
            CopyCode(code.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var name = (language.Text ?? string.Empty).Trim();
            // FencedCode.replacing: line breaks are dropped; a backtick switches the fence to tildes.
            name = name.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
            var problem = save(name, code.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            if (problem is null) return;
            args.Cancel = true;
            issue.Text = problem;
            issue.Visibility = Visibility.Visible;
        };
        _codeSheet = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _codeSheet = null;
        }
    }

    // The open code sheet, for the automation hooks (NoteEditor.SourceHooks).
    private ContentDialog? _codeSheet;

    private static void CopyCode(string code)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(code.Replace("\n", "\r\n", StringComparison.Ordinal));
        try
        {
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            App.Log(error);
        }
    }
}
