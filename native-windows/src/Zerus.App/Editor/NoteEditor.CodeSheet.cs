using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The code sheet (MacBlockEditors MacCodeEditor): one "Code block" sheet
/// with the language (an editable list of the highlighted languages) and the
/// code, Copy code, and Save code, which replaces both as one undo step. The
/// code can also be edited in place in the block.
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
        var block = Blocks[index];
        var original = block.Source;
        // An AutoSuggestBox, not an editable ComboBox: the list suggests the
        // highlighted languages without replacing what is typed ("js" stays "js").
        var language = new AutoSuggestBox
        {
            Header = "Language (optional)",
            PlaceholderText = "Language (optional)",
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
            Text = CodeLanguageAt(index),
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
            Text = block.Text.Replace('\n', '\r'),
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
        var saved = false;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var at = IndexOf(row);
            if (at < 0 || !ReferenceEquals(session, _session) || Blocks[at].Kind != BlockKind.Code || Blocks[at].Source != original)
            {
                args.Cancel = true;
                issue.Text = "The code block changed. Close this sheet and open it again.";
                issue.Visibility = Visibility.Visible;
                return;
            }
            var name = (language.Text ?? string.Empty).Trim();
            if (name.Contains('`', StringComparison.Ordinal) || name.IndexOfAny(['\r', '\n']) >= 0)
            {
                args.Cancel = true;
                issue.Text = "A language can't contain backticks or line breaks.";
                issue.Visibility = Visibility.Visible;
                return;
            }
            var text = code.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (text == Blocks[at].Text && name == CodeLanguageAt(at)) return;
            Record(ChangeKind.Structure, new CaretTarget(at, 0));
            if (!Document.ReplaceCode(at, text, name))
            {
                args.Cancel = true;
                issue.Text = "This code block couldn't be saved with that language.";
                issue.Visibility = Visibility.Visible;
                return;
            }
            saved = true;
        };
        await dialog.ShowAsync();
        if (!saved || !ReferenceEquals(session, _session)) return;
        session.MarkChanged();
        // The block is replaced (a new fence or indented code made fenced).
        Sync();
    }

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
