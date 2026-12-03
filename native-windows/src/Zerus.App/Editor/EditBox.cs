using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>How one stretch of the block's Markdown source is drawn while it
/// is edited. <see cref="Marker"/> is syntax (asterisks, backticks, link
/// targets …) and is dimmed; the rest carries its inline style.</summary>
internal readonly record struct EditSpan(int Start, int Length, InlineStyle Style, bool Marker, Windows.UI.Color? Colour = null);

/// <summary>
/// The text field of a block being edited: a plain-text <see cref="RichEditBox"/>
/// holding the block's Markdown source exactly, with inline formatting drawn
/// over it while typing (MacRichEditor shows formatting as you type). Only
/// character formatting changes; the text, and so the saved Markdown, is
/// never altered by the styling. Rich paste, formatting shortcuts and the
/// control's own undo are turned off; the editor owns those.
/// <para>Live preview (<see cref="HideMarkers"/>): Markdown syntax is hidden
/// (RichEdit's hidden character format, still part of the text) except in
/// the formatted stretch the caret or selection touches, where it shows
/// dimmed. Copy and cut always take the Markdown source.</para>
/// </summary>
internal sealed partial class EditBox
{
    private readonly bool _paragraphMark;
    private string? _text;
    private bool _composing;
    private string? _shown;

    public EditBox(bool multiline)
    {
        Control = new RichEditBox
        {
            AcceptsReturn = multiline,
            TextWrapping = TextWrapping.Wrap,
            ClipboardCopyFormat = RichEditClipboardFormat.PlainText,
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
            IsSpellCheckEnabled = !multiline,
            IsTextPredictionEnabled = !multiline,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 0,
            Background = null,
        };
        // The editor's document keeps undo; Ctrl+Z never reaches the control.
        Control.Document.UndoLimit = 0;
        Control.Document.SetText(TextSetOptions.None, string.Empty);
        Control.Document.GetText(TextGetOptions.None, out var empty);
        _paragraphMark = empty.EndsWith('\r');
        Control.TextChanged += OnTextChanged;
        // Loading and focus re-apply the control's colour and font to all of
        // the text; draw the formatting again afterwards.
        Control.Loaded += (_, _) => RestyleSoon();
        Control.GotFocus += (_, _) => RestyleSoon();
        Control.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.ForegroundProperty, (_, _) => RestyleSoon());
        Control.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.FontFamilyProperty, (_, _) => RestyleSoon());
        Control.SelectionChanged += (sender, e) =>
        {
            // Moving into or out of a formatted stretch shows or hides its syntax.
            if (HideMarkers && !_composing && ShownKey() != _shown) Restyle();
            SelectionChanged?.Invoke(sender, e);
        };
        Control.CopyingToClipboard += (_, e) =>
        {
            e.Handled = true;
            CopySource();
        };
        Control.CuttingToClipboard += (_, e) =>
        {
            e.Handled = true;
            if (SelectionLength == 0) return;
            // A refused copy (a missing attachment) leaves the text as it is.
            if (!CopySource()) return;
            var start = SelectionStart;
            if (HideMarkers)
            {
                // Formatting cut by the selection stays closed on each side (the Mac's text view).
                var text = Text;
                var left = InlineMarkdown.Slice(text, 0, start);
                Text = left + InlineMarkdown.Slice(text, Math.Min(text.Length, start + SelectionLength), text.Length);
                Select(left.Length, 0);
                return;
            }
            Text = Text.Remove(start, SelectionLength);
            Select(start, 0);
        };
        Control.Paste += OnPaste;
        Control.TextCompositionStarted += (_, _) => _composing = true;
        Control.TextCompositionEnded += (_, _) =>
        {
            _composing = false;
            Restyle();
        };
        // The text menus offer Bold/Italic/Underline for rich text; this text is Markdown.
        foreach (var flyout in new[] { Control.ContextFlyout, Control.SelectionFlyout })
        {
            if (flyout is TextCommandBarFlyout commands)
            {
                commands.Opening += (_, _) =>
                {
                    for (var index = commands.PrimaryCommands.Count - 1; index >= 0; index--)
                    {
                        if (commands.PrimaryCommands[index] is AppBarToggleButton) commands.PrimaryCommands.RemoveAt(index);
                    }
                };
            }
        }
    }

    public RichEditBox Control { get; }

    /// <summary>Hide Markdown syntax outside the caret's formatted stretch.</summary>
    public bool HideMarkers { get; set; }

    /// <summary>Adds the Zerus fragment and rich forms to a copy
    /// (NoteEditor.AddFragment); false refuses the copy.</summary>
    public Func<Windows.ApplicationModel.DataTransfer.DataPackage, string, bool>? Enrich { get; set; }

    /// <summary>Spans for the current text, from the owning block.</summary>
    public Func<string, IReadOnlyList<EditSpan>>? Spans { get; set; }

    /// <summary>Dimmed colour for Markdown syntax.</summary>
    public Windows.UI.Color MarkerColour { get; set; }

    /// <summary>Colour for links and inline code.</summary>
    public Windows.UI.Color AccentColour { get; set; }

    public event EventHandler? TextChanged;

    public event RoutedEventHandler? SelectionChanged;

    public event TextControlPasteEventHandler? Paste;

    /// <summary>The Markdown source, with <c>\r</c> line breaks like a TextBox.</summary>
    public string Text
    {
        get
        {
            Control.Document.GetText(TextGetOptions.None, out var text);
            return _paragraphMark && text.EndsWith('\r') ? text[..^1] : text;
        }
        set
        {
            value = value.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');
            if (value == Text)
            {
                // An empty block loads as no change; the next text set is an edit
                // (Insert image into an empty line was otherwise lost).
                _text ??= value;
                return;
            }
            // The first text is the block as loaded, not an edit.
            _text ??= value;
            Control.Document.SetText(TextSetOptions.None, value);
            Restyle();
        }
    }

    public int SelectionStart => Math.Min(Control.Document.Selection.StartPosition, Text.Length);

    public int SelectionLength
    {
        get
        {
            var length = Text.Length;
            var selection = Control.Document.Selection;
            return Math.Max(0, Math.Min(selection.EndPosition, length) - Math.Min(selection.StartPosition, length));
        }
    }

    public string SelectedText => Text.Substring(SelectionStart, SelectionLength);

    public XamlRoot XamlRoot => Control.XamlRoot;

    public void Select(int start, int length) => Control.Document.Selection.SetRange(start, start + length);

    public void SelectAll() => Select(0, Text.Length);

    public bool Focus(FocusState state) => Control.Focus(state);

    public Microsoft.UI.Xaml.Media.GeneralTransform TransformToVisual(UIElement? visual) => Control.TransformToVisual(visual);

    /// <summary>Like <see cref="TextBox.GetRectFromCharacterIndex"/>: the
    /// character's box relative to the control, as a zero-width edge.</summary>
    public Rect GetRectFromCharacterIndex(int index, bool trailingEdge)
    {
        var length = Text.Length;
        index = Math.Clamp(index, 0, length);
        var range = Control.Document.GetRange(index, Math.Min(index + 1, length));
        range.GetRect(PointOptions.ClientCoordinates, out var rect, out _);
        return new Rect(trailingEdge ? rect.Right : rect.Left, rect.Top, 0, rect.Height);
    }

    /// <summary>Reports a programmatic text change now: a RichEditBox that
    /// was just created and isn't loaded yet may never raise TextChanged for it
    /// (Insert image into a line that wasn't being edited). A later event for
    /// the same text is ignored.</summary>
    public void NotifyChanged()
    {
        _text = Text;
        Restyle();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTextChanged(object sender, RoutedEventArgs e)
    {
        var text = Text;
        // Formatting also raises TextChanged; only text changes count.
        if (text == _text) return;
        _text = text;
        Restyle();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool _restylePending;

    private void RestyleSoon()
    {
        if (_restylePending) return;
        _restylePending = true;
        Control.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _restylePending = false;
            Restyle();
        });
    }

    /// <summary>The text's colour in every visual state, so hovering or
    /// focusing does not repaint the formatting away.</summary>
    public void SetForeground(Brush brush)
    {
        Control.Foreground = brush;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" })
        {
            Control.Resources[key] = brush;
        }
    }

    /// <summary>Redraws the inline formatting over the whole text.</summary>
    public void Restyle()
    {
        if (_composing) return;
        var document = Control.Document;
        var text = Text;
        var baseColour = (Control.Foreground as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Black;
        var family = Control.FontFamily.Source.Split(',')[0].Trim();
        var weight = Control.FontWeight.Weight;
        document.BatchDisplayUpdates();
        try
        {
            var all = document.GetRange(0, text.Length + (_paragraphMark ? 1 : 0));
            var format = all.CharacterFormat;
            format.Weight = weight;
            format.Italic = FormatEffect.Off;
            format.Underline = UnderlineType.None;
            format.Strikethrough = FormatEffect.Off;
            format.ForegroundColor = baseColour;
            format.Name = family;
            format.Hidden = FormatEffect.Off;
            _shown = ShownKey();
            if (Spans is null || text.Length == 0) return;
            var spans = Spans(text);
            (int Start, int End) shown = HideMarkers ? ShownRange(spans) : (0, text.Length);
            foreach (var span in spans)
            {
                if (span.Length <= 0 || span.Start < 0 || span.Start + span.Length > text.Length) continue;
                var character = document.GetRange(span.Start, span.Start + span.Length).CharacterFormat;
                if (span.Colour is { } colour)
                {
                    character.ForegroundColor = colour;
                    continue;
                }
                if (span.Marker)
                {
                    if (span.Start >= shown.Start && span.Start + span.Length <= shown.End) character.ForegroundColor = MarkerColour;
                    else character.Hidden = FormatEffect.On;
                    continue;
                }
                var style = span.Style;
                if (style.HasFlag(InlineStyle.Bold)) character.Weight = weight >= 600 ? 800 : 600;
                if (style.HasFlag(InlineStyle.Italic)) character.Italic = FormatEffect.On;
                if (style.HasFlag(InlineStyle.Strike)) character.Strikethrough = FormatEffect.On;
                if (style.HasFlag(InlineStyle.Underline) || style.HasFlag(InlineStyle.Link)) character.Underline = UnderlineType.Single;
                if (style.HasFlag(InlineStyle.Code)) character.Name = "Cascadia Mono";
                if (style.HasFlag(InlineStyle.Code) || style.HasFlag(InlineStyle.Link) || style.HasFlag(InlineStyle.WikiLink) || style.HasFlag(InlineStyle.Image))
                {
                    character.ForegroundColor = AccentColour;
                }
            }
        }
        finally
        {
            document.ApplyDisplayUpdates();
        }
    }

    /// <summary>The selection, for telling when the shown stretch may change.</summary>
    private string ShownKey()
    {
        var selection = Control.Document.Selection;
        return HideMarkers ? selection.StartPosition + ":" + selection.EndPosition : string.Empty;
    }

    /// <summary>The formatted stretch (syntax and formatted text without
    /// plain text between) that the caret or selection touches; its syntax
    /// stays visible. Empty when the caret is in plain text.</summary>
    private (int Start, int End) ShownRange(IReadOnlyList<EditSpan> spans)
    {
        var text = Text;
        var formatted = new bool[text.Length];
        foreach (var span in spans)
        {
            for (var index = Math.Max(0, span.Start); index < Math.Min(text.Length, span.Start + span.Length); index++) formatted[index] = true;
        }
        var from = SelectionStart;
        var to = from + SelectionLength;
        var start = -1;
        var end = -1;
        var index2 = 0;
        while (index2 < text.Length)
        {
            if (!formatted[index2])
            {
                index2++;
                continue;
            }
            var runStart = index2;
            while (index2 < text.Length && formatted[index2]) index2++;
            // A caret just before or after the stretch counts as in it.
            if (runStart <= to && index2 >= from)
            {
                if (start < 0) start = runStart;
                end = index2;
            }
        }
        return start < 0 ? (0, 0) : (start, end);
    }

    /// <returns>False when the copy was refused (the clipboard is unchanged).</returns>
    internal bool CopySource()
    {
        if (SelectionLength == 0) return false;
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        // Formatting or a link cut by the selection keeps its markers around the
        // selected part, as the Mac copies it (InlineMarkdown.Slice).
        var text = Text;
        var markdown = HideMarkers
            ? InlineMarkdown.Slice(text, SelectionStart, Math.Min(text.Length, SelectionStart + SelectionLength))
            : SelectedText;
        markdown = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        package.SetText(markdown.Replace("\n", "\r\n", StringComparison.Ordinal));
        if (HideMarkers && Enrich is { } enrich && !enrich(package, markdown)) return false;
        try
        {
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            App.Log(error);
        }
        return true;
    }

    /// <summary>Lets the block handle the paste; otherwise pastes plain text
    /// (a rich paste would bring formatting the Markdown can't keep).</summary>
    private async void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        Paste?.Invoke(this, e);
        if (e.Handled) return;
        e.Handled = true;
        string text;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
            text = await content.GetTextAsync();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            App.Log(error);
            return;
        }
        text = text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');
        var start = SelectionStart;
        var current = Text;
        Text = current.Remove(start, Math.Min(SelectionLength, current.Length - start)).Insert(start, text);
        Select(start + text.Length, 0);
    }

    /// <summary>The spans of a line block: formatted text in its style, and
    /// every source character the formatting hides (markers, link targets,
    /// escapes) dimmed.</summary>
    public static IReadOnlyList<EditSpan> InlineSpans(string text)
    {
        var styles = new InlineStyle?[text.Length];
        foreach (var run in InlineMarkdown.Parse(text))
        {
            // A <br> tag is syntax while editing: the line break shows when displayed.
            if (run.Text == "\n" && run.SourceOffsets is [var tag] && tag < text.Length && text[tag] == '<') continue;
            foreach (var offset in run.SourceOffsets)
            {
                if (offset >= 0 && offset < text.Length) styles[offset] = run.Style;
            }
        }
        var spans = new List<EditSpan>();
        var start = 0;
        for (var index = 1; index <= text.Length; index++)
        {
            if (index < text.Length && styles[index] == styles[start]) continue;
            var style = styles[start];
            if (style is null || style != InlineStyle.None)
            {
                spans.Add(new EditSpan(start, index - start, style ?? InlineStyle.None, style is null));
            }
            start = index;
        }
        return spans;
    }
}
