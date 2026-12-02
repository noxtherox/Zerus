using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// What the Mac's code sheet (MacCodeEditor) adds to editing code in
/// place: the block's language, and copying the code. The code itself is
/// edited in the block.
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>The code block's menu: Edit Code, Language…, Copy Code, Turn into Text.</summary>
    internal MenuFlyout CodeMenu(BlockRow row)
    {
        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = "Edit Code" };
        edit.Click += (_, _) => row.BeginEdit(0);
        menu.Items.Add(edit);
        var language = new MenuFlyoutItem { Text = "Language…" };
        language.Click += async (_, _) => await ChangeCodeLanguageAsync(row);
        menu.Items.Add(language);
        var copy = new MenuFlyoutItem { Text = "Copy Code" };
        copy.Click += (_, _) => CopyCode(row);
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

    /// <summary>The code sheet's Language field.</summary>
    internal async Task ChangeCodeLanguageAsync(BlockRow row)
    {
        var index = IndexOf(row);
        if (index < 0 || Blocks[index].Kind != BlockKind.Code || _session is not { } session) return;
        var box = new TextBox { Text = Blocks[index].CodeLanguage, PlaceholderText = "Language (optional)", Width = 320 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Language");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Code block language",
            Content = box,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = EditorStyle.Dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        index = IndexOf(row);
        if (index < 0 || !ReferenceEquals(session, _session) || Blocks[index].Kind != BlockKind.Code) return;
        var before = Blocks[index].Source;
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        if (!Document.SetCodeLanguage(index, box.Text))
        {
            ReportProblem("A language can't contain backticks or line breaks.");
            return;
        }
        if (Blocks[index].Source == before) return;
        session.MarkChanged();
        // Indented code becomes fenced: the block is replaced.
        Sync();
        if (IndexOf(row) >= 0) row.Refresh();
    }

    private static void CopyCode(BlockRow row)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(row.Block.Text.Replace("\n", "\r\n", StringComparison.Ordinal));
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
