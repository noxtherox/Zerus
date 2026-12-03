using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App.Links;

/// <summary>
/// A <c>.md</c>, <c>.markdown</c> or <c>.txt</c> attachment edited in place
/// (<c>MacFilePreview</c> with <c>MacFilePreviewDraft</c>): valid UTF-8 opens
/// in a plain-text box with Save; anything else shows "Text preview
/// unavailable" and keeps its bytes. Saving keeps a byte-order mark and the
/// file's line endings, and refuses when the file changed on disk
/// (<see cref="TextFileDraft"/>).
/// </summary>
internal sealed partial class TextAttachmentEditor : UserControl
{
    private readonly TextBox _text = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
        Margin = new Thickness(15),
    };
    private readonly TextBlock _issue = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _save = new() { Content = "Save" };
    private TextFileDraft? _draft;
    private string _newline = "\n";

    public TextAttachmentEditor(string path)
    {
        AutomationProperties.SetName(_text, "Attachment text");
        AutomationProperties.SetName(_issue, "Attachment status");
        AutomationProperties.SetName(_save, "Save");
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        _save.Click += (_, _) => Save();
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bar = new Grid { Padding = new Thickness(15), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_issue);
        Grid.SetColumn(_save, 1);
        bar.Children.Add(_save);
        Grid.SetRow(bar, 1);
        layout.Children.Add(bar);
        try
        {
            _draft = TextFileDraft.Load(path);
            _newline = _draft.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            _text.Text = _draft.Text;
            layout.Children.Add(_text);
            _issue.Text = TextFileDraft.EditHint;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            layout.Children.Add(DocumentPreview.Unavailable(TextPreview.UnavailableTitle, TextPreview.UnavailableDetail, ""));
            _issue.Text = error.Message;
            _save.IsEnabled = false;
        }
        Content = layout;
    }

    /// <summary>The box's text with the file's line endings (a TextBox reports CR).</summary>
    private string Edited() => Normalize(_text.Text).Replace("\n", _newline, StringComparison.Ordinal);

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private void Save()
    {
        if (_draft is not { } draft) return;
        try
        {
            // Unchanged text keeps the file's bytes even when its line endings are mixed.
            var current = TextPreview.Decode(draft.Original);
            if (current is not null && Normalize(current) == Normalize(_text.Text))
            {
                draft.Save(current);
            }
            else
            {
                draft.Save(Edited());
            }
            _issue.Text = "Saved";
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }
}
