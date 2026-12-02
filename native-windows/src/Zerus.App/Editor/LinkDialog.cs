using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App.Editor;

/// <summary>What the link sheet chose: a web address or a vault note with
/// display text, or <see cref="Remove"/>.</summary>
internal sealed record LinkChoice(string? WebAddress, ScannedNote? Note, string Label, bool Remove);

/// <summary>
/// Insert link / Edit link (MacInlineLinkEditView): Web URL or Vault note,
/// a note search (title or path, up to 50), display text, and for an existing
/// link Remove link and Copy link. Web addresses must be http(s)
/// (MacWebAddress.canonical); a note must be chosen from the vault.
/// </summary>
internal static class LinkDialog
{
    // MacInlineLinkEditView's saved "zerus.mac.editor.linkOption" (AppSettings.LinkOption).
    private static bool NoteChoice
    {
        get => Zerus.App.Models.AppSettings.Current.LinkOption != "web";
        set
        {
            var settings = Zerus.App.Models.AppSettings.Current;
            var option = value ? "note" : "web";
            if (settings.LinkOption == option) return;
            settings.LinkOption = option;
            settings.Save();
        }
    }

    /// <param name="destination">The existing link's destination (null to insert).</param>
    /// <param name="current">The note the existing link names, when it resolves.</param>
    /// <param name="copyText">What Copy link puts on the clipboard.</param>
    public static async Task<LinkChoice?> ShowAsync(FrameworkElement owner, IReadOnlyList<ScannedNote> notes, string? destination, bool isNoteLink, ScannedNote? current, string label, string? copyText)
    {
        if (owner.XamlRoot is null) return null;
        var editing = destination is not null;
        var noteMode = editing ? isNoteLink : NoteChoice;
        ScannedNote? chosen = current;

        var kind = new RadioButtons { MaxColumns = 2, Header = "Link destination" };
        kind.Items.Add("Web URL");
        kind.Items.Add("Vault note");
        kind.SelectedIndex = noteMode ? 1 : 0;
        var address = new TextBox { Header = "Web URL", PlaceholderText = "https://…", Text = editing && !isNoteLink ? destination! : string.Empty, IsSpellCheckEnabled = false };
        var query = new TextBox { Header = "Find a note", PlaceholderText = "Title or path" };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 170, BorderThickness = new Thickness(1), BorderBrush = BlockRow.Brush("CardStrokeColorDefaultBrush"), CornerRadius = new CornerRadius(4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Notes");
        var empty = new TextBlock { Text = "No matching notes.", Opacity = 0.7, Visibility = Visibility.Collapsed };
        var notePanel = new StackPanel { Spacing = 6 };
        notePanel.Children.Add(query);
        notePanel.Children.Add(list);
        notePanel.Children.Add(empty);
        var display = new TextBox { Header = "Display text", Text = label };
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };

        var shown = new List<ScannedNote>();
        void Fill()
        {
            var terms = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
            shown.Clear();
            shown.AddRange(notes
                .Where(note => !NoteOperations.IsTrashed(note.Path)
                    && terms.All(term => compare.IndexOf(note.Title + " " + note.Path, term, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0))
                .OrderBy(note => note.Title, Comparer<string>.Create((a, b) => compare.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering)))
                .ThenBy(note => note.Path, StringComparer.OrdinalIgnoreCase)
                .Take(50));
            list.Items.Clear();
            foreach (var note in shown)
            {
                var row = new StackPanel { Padding = new Thickness(0, 4, 0, 4) };
                row.Children.Add(new TextBlock { Text = note.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(new TextBlock { Text = note.Path, FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new ListViewItem { Content = row };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, "Link to " + note.Title + ", " + note.Path);
                list.Items.Add(item);
            }
            empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (chosen is not null && shown.FindIndex(note => note.Path == chosen.Path) is var index and >= 0) list.SelectedIndex = index;
        }
        query.TextChanged += (_, _) => Fill();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0 && list.SelectedIndex < shown.Count)
            {
                chosen = shown[list.SelectedIndex];
                issue.Visibility = Visibility.Collapsed;
            }
        };
        Fill();

        void ShowMode()
        {
            var note = kind.SelectedIndex == 1;
            notePanel.Visibility = note ? Visibility.Visible : Visibility.Collapsed;
            address.Visibility = note ? Visibility.Collapsed : Visibility.Visible;
        }
        kind.SelectionChanged += (_, _) =>
        {
            NoteChoice = kind.SelectedIndex == 1;
            issue.Visibility = Visibility.Collapsed;
            ShowMode();
            (kind.SelectedIndex == 1 ? query : address).Focus(FocusState.Programmatic);
        };
        ShowMode();

        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(kind);
        panel.Children.Add(address);
        panel.Children.Add(notePanel);
        panel.Children.Add(display);
        panel.Children.Add(issue);
        LinkChoice? result = null;
        ContentDialog? dialog = null;
        if (editing)
        {
            // Remove link and Copy link (the sheet's leading buttons).
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var remove = new Button { Content = "Remove link" };
            remove.Click += (_, _) =>
            {
                result = new LinkChoice(null, null, display.Text, Remove: true);
                dialog?.Hide();
            };
            var copy = new Button { Content = "Copy link" };
            copy.Click += (_, _) =>
            {
                var package = new DataPackage();
                package.SetText(copyText ?? destination!);
                Clipboard.SetContent(package);
                Clipboard.Flush();
            };
            actions.Children.Add(remove);
            actions.Children.Add(copy);
            panel.Children.Add(actions);
        }

        dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            RequestedTheme = EditorStyle.Dark ? ElementTheme.Dark : ElementTheme.Light,
            Title = editing ? "Edit link" : "Insert link",
            Content = panel,
            PrimaryButtonText = "Save link",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string? problem = null;
            var text = display.Text;
            if (text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal) || text.Contains('\u2028', StringComparison.Ordinal))
            {
                problem = "Display text must stay on one line.";
            }
            else if (kind.SelectedIndex == 1)
            {
                if (chosen is null || !notes.Any(note => note.Path == chosen.Path)) problem = "Choose a note from the vault.";
                else result = new LinkChoice(null, chosen, text, Remove: false);
            }
            else if (WebAddress.Canonical(address.Text.Trim()) is { } canonical)
            {
                result = new LinkChoice(canonical, null, text, Remove: false);
            }
            else
            {
                problem = "Enter a valid http or https web URL.";
            }
            if (problem is null) return;
            args.Cancel = true;
            issue.Text = problem;
            issue.Visibility = Visibility.Visible;
        };
        dialog.Opened += (_, _) => (kind.SelectedIndex == 1 ? query : address).Focus(FocusState.Programmatic);
        await dialog.ShowAsync();
        return result;
    }
}
