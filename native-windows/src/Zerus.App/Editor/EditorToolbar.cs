using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The formatting toolbar above the note (MacWorkspaceView.formatToolbar):
/// undo/redo, the Paragraph menu, bold/italic/underline/inline code,
/// bullet list, checklist, horizontal rule, link, image, attach, the
/// "Tables and code" menu, Find and Focus mode. Buttons never take focus, so
/// the block being edited keeps its caret; menus act on the last caret.
/// </summary>
internal static class EditorToolbar
{
    public static FrameworkElement Create(NoteEditor editor)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(14, 2, 14, 2) };

        Button Glyph(string glyph, string name, string action, string? shortcut = null)
        {
            var button = Plain(new FontIcon { Glyph = glyph, FontSize = 14 }, name + (shortcut is null ? string.Empty : " (" + shortcut + ")"));
            button.Click += (_, _) => editor.Command(action);
            row.Children.Add(button);
            return button;
        }
        void Separator() => row.Children.Add(new Border { Width = 1, Height = 16, Margin = new Thickness(6, 0, 6, 0), Background = BlockRow.Brush("DividerStrokeColorDefaultBrush") });

        Glyph("", "Undo", "undo", "Ctrl+Z");
        Glyph("", "Redo", "redo", "Ctrl+Y");
        Separator();

        var paragraph = new MenuFlyout();
        void Item(MenuFlyout menu, string text, string action, string? shortcut = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
            item.Click += (_, _) => editor.Command(action);
            menu.Items.Add(item);
        }
        Item(paragraph, "Indent List Item", "indent", "Tab");
        Item(paragraph, "Outdent List Item", "outdent", "Shift+Tab");
        paragraph.Items.Add(new MenuFlyoutSeparator());
        Item(paragraph, "Continue After Code or Table", "exitCode", "Ctrl+Enter");
        Item(paragraph, "Turn Code Block into Text", "codeToText");
        Item(paragraph, "Toggle Checklist Item", "toggleChecklist", "Ctrl+Shift+Enter");
        paragraph.Items.Add(new MenuFlyoutSeparator());
        Item(paragraph, "Paragraph", "paragraph", "Ctrl+Alt+0");
        for (var level = 1; level <= 6; level++) Item(paragraph, "Heading " + level, "h" + level, "Ctrl+Alt+" + level);
        Item(paragraph, "Quote", "quote");
        Item(paragraph, "Numbered List", "ordered");
        var paragraphButton = new DropDownButton
        {
            Content = new TextBlock { Text = "Paragraph", FontSize = 12 },
            Flyout = paragraph,
            Padding = new Thickness(8, 3, 6, 3),
            Background = null,
            BorderThickness = new Thickness(0),
        };
        Describe(paragraphButton, "Paragraph style");
        row.Children.Add(paragraphButton);

        Glyph("", "Bold", "bold", "Ctrl+B");
        Glyph("", "Italic", "italic", "Ctrl+I");
        Glyph("", "Underline", "underline", "Ctrl+U");
        Glyph("", "Inline code", "code", "Ctrl+E");
        Separator();
        Glyph("", "Bullet list", "bullet");
        Glyph("", "Checklist", "checklist");
        var rule = Plain(new TextBlock { Text = "—", FontSize = 14 }, "Insert horizontal rule");
        rule.Click += (_, _) => editor.Command("rule");
        row.Children.Add(rule);

        var link = new MenuFlyout();
        Item(link, "Insert or Edit Link…", "link", "Ctrl+K");
        Item(link, "Note Link Suggestions", "noteLink");
        row.Children.Add(Menu(new FontIcon { Glyph = "", FontSize = 14 }, "Link", link));
        Glyph("", "Insert image", "image");
        var attach = Glyph("", "Attach a file", "attach");

        // Tables and code (MacBlockMenu): rebuilt from the current note when opened.
        var blocks = new MenuFlyout();
        blocks.Opening += (_, _) =>
        {
            blocks.Items.Clear();
            Item(blocks, "Insert Table", "table");
            var tables = editor.BlocksOfKind(BlockKind.Table);
            for (var i = 0; i < tables.Count; i++)
            {
                var index = tables[i];
                var item = new MenuFlyoutItem { Text = "Edit Table " + (i + 1) };
                item.Click += (_, _) => editor.EditBlock(index);
                blocks.Items.Add(item);
            }
            blocks.Items.Add(new MenuFlyoutSeparator());
            if (AppSettings.Current.CodeBlocks) Item(blocks, "Insert Code Block", "codeblock");
            var codes = editor.BlocksOfKind(BlockKind.Code);
            for (var i = 0; i < codes.Count; i++)
            {
                var index = codes[i];
                var language = editor.CodeLanguageAt(index);
                var item = new MenuFlyoutItem { Text = "Edit Code " + (i + 1) + (language.Length > 0 ? " · " + language : string.Empty) };
                item.Click += (_, _) => editor.EditBlock(index);
                blocks.Items.Add(item);
            }
            if (blocks.Items[^1] is MenuFlyoutSeparator) blocks.Items.RemoveAt(blocks.Items.Count - 1);
        };
        row.Children.Add(Menu(new FontIcon { Glyph = "", FontSize = 14 }, "Tables and code", blocks));
        Separator();
        var find = Glyph("", "Find in note", "find", "Ctrl+Shift+F");
        var focus = Glyph("", "Focus mode", "focus");
        row.Loaded += (_, _) =>
        {
            foreach (var (button, action) in new[] { (attach, "attach"), (find, "find"), (focus, "focus") })
            {
                button.Visibility = editor.Handles(action) ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        editor.FocusModeShown += (_, on) =>
        {
            ((FontIcon)focus.Content).Glyph = on ? "" : "";
            Describe(focus, on ? "Exit focus mode" : "Focus mode");
        };

        return new ScrollViewer
        {
            Content = row,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private static Button Plain(UIElement content, string name)
    {
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(7, 4, 7, 4),
            MinWidth = 0,
            Background = null,
            BorderThickness = new Thickness(0),
            // Keeps keyboard focus (and the caret) in the block being edited.
            AllowFocusOnInteraction = false,
            IsTabStop = false,
        };
        Describe(button, name);
        return button;
    }

    private static Button Menu(UIElement content, string name, MenuFlyout flyout)
    {
        var button = Plain(content, name);
        button.Flyout = flyout;
        return button;
    }

    private static void Describe(FrameworkElement element, string name)
    {
        ToolTipService.SetToolTip(element, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, System.Text.RegularExpressions.Regex.Replace(name, @" \(.*\)$", string.Empty));
    }
}
