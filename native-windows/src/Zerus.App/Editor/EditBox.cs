using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>How one stretch of a code block is coloured while it is edited.</summary>
internal readonly record struct EditSpan(int Start, int Length, InlineStyle Style, bool Marker, Windows.UI.Color? Colour = null);

/// <summary>
/// The text field of a block being edited, a <see cref="RichEditBox"/>.
/// <para>Rich text (<see cref="Rich"/>, every block but code and tables)
/// works like the Mac's text view (MacRichEditor): the field holds the
/// formatted text without its Markdown syntax, drawn exactly as the block
/// shows it when idle, so starting to edit moves nothing. Each change to the
/// shown text becomes a change to the Markdown (InlineEditing), which stays
/// the block's text: <see cref="Text"/>, the selection and character
/// positions are all in the Markdown source.</para>
/// <para>Code shows its source as it is, with lexical colours.</para>
/// Rich paste, formatting shortcuts and the control's own undo are turned
/// off; the editor owns those.
/// </summary>
internal sealed partial class EditBox
{
    private readonly bool _paragraphMark;
    private string _source = string.Empty;
    private InlineRendering _shown = InlineRendering.Plain(string.Empty);
    private string _display = string.Empty;
    private string? _reported;
    private bool _composing;
    private bool _updating;
    private bool _rich;
    // Where typing goes next (InlineEditing.Typing) and pending Bold/Italic…
    // with nothing selected, while the caret stays at _typingAt.
    private InlineEditing.Typing? _typing;
    private (string Open, string Close)? _wrap;
    private int _typingAt = -1;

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
        // The box grows with its text; its own scrolling only nudged the text
        // a pixel when the caret was placed (and kept the wheel from the note).
        ScrollViewer.SetVerticalScrollMode(Control, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(Control, ScrollBarVisibility.Disabled);
        // The editor's document keeps undo; Ctrl+Z never reaches the control.
        Control.Document.UndoLimit = 0;
        Control.Document.SetText(TextSetOptions.None, string.Empty);
        Control.Document.GetText(TextGetOptions.None, out var empty);
        _paragraphMark = empty.EndsWith('\r');
        Control.TextChanged += OnTextChanged;
        // A new width wraps the text again (FitHeight).
        Control.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.01) FitHeightSoon();
        };
        // Loading and focus re-apply the control's colour and font to all of
        // the text; draw the formatting again afterwards.
        Control.Loaded += (_, _) => RestyleSoon();
        Control.GotFocus += (_, _) => RestyleSoon();
        Control.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.ForegroundProperty, (_, _) => RestyleAfterLayout());
        Control.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.FontFamilyProperty, (_, _) => RestyleAfterLayout());
        Control.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Control.FontSizeProperty, (_, _) => RestyleAfterLayout());
        Control.SelectionChanged += (sender, e) =>
        {
            // Typing moves the caret before TextChanged reports the text; the
            // edit is handled (and the block told) there.
            if (_updating || DocumentText() != _display) return;
            // Moving the caret ends pending formatting for typed text.
            if (DisplaySelection() is var (start, end) && (start != end || start != _typingAt))
            {
                _typing = null;
                _wrap = null;
                _typingAt = -1;
            }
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
            DeleteSelection();
        };
        Control.Paste += OnPaste;
        Control.TextCompositionStarted += (_, _) => _composing = true;
        Control.TextCompositionEnded += (_, _) =>
        {
            _composing = false;
            if (DocumentText() != _display) ApplyTyping(DocumentText());
            else Restyle();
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

    /// <summary>Shows formatted text without its Markdown syntax (every block but code and tables).</summary>
    public bool Rich
    {
        get => _rich;
        set
        {
            if (_rich == value) return;
            _rich = value;
            Render();
            ShowDocument();
        }
    }

    /// <summary>Adds the Zerus fragment and rich forms to a copy
    /// (NoteEditor.AddFragment); false refuses the copy.</summary>
    public Func<Windows.ApplicationModel.DataTransfer.DataPackage, string, bool>? Enrich { get; set; }

    /// <summary>Colours for code (lexical spans of the source).</summary>
    public Func<string, IReadOnlyList<EditSpan>>? Spans { get; set; }

    /// <summary>Colour for links, images and inline code.</summary>
    public Windows.UI.Color AccentColour { get; set; }

    /// <summary>Crosses out all of the text (a completed task, as displayed).</summary>
    public bool StrikeAll { get; set; }

    // Paragraph layout, the same as the displayed block's (BlockRow.StyleText).
    public double LineHeight { get; set; }

    public bool Justified { get; set; }

    public double FirstLineIndent { get; set; }

    public event EventHandler? TextChanged;

    public event RoutedEventHandler? SelectionChanged;

    public event TextControlPasteEventHandler? Paste;

    /// <summary>The Markdown source, with <c>\r</c> line breaks like a TextBox.
    /// Setting it after the first time is an edit (TextChanged follows).</summary>
    public string Text
    {
        get => _source;
        set
        {
            value = Normalize(value);
            // The first text is the block as loaded, not an edit.
            _reported ??= value;
            if (value == _source) return;
            Replace(value);
            // Reported once the caller has placed the selection, as the control's own event would.
            Control.DispatcherQueue.TryEnqueue(Report);
        }
    }

    /// <summary>Shows the block's text as it is now, without reporting an edit.</summary>
    public void Load(string value)
    {
        value = Normalize(value);
        _reported = value;
        if (value != _source) Replace(value);
    }

    public int SelectionStart
    {
        get
        {
            var (start, end) = DisplaySelection();
            return start == end ? _shown.CaretToSource(start) : _shown.SelectionStartToSource(start);
        }
    }

    public int SelectionLength
    {
        get
        {
            var (start, end) = DisplaySelection();
            return start == end ? 0 : Math.Max(0, _shown.SelectionEndToSource(end) - _shown.SelectionStartToSource(start));
        }
    }

    public string SelectedText => _source.Substring(SelectionStart, Math.Min(SelectionLength, _source.Length - SelectionStart));

    public XamlRoot XamlRoot => Control.XamlRoot;

    /// <summary>Selects source characters (the shown characters they cover).</summary>
    public void Select(int start, int length)
    {
        start = Math.Clamp(start, 0, _source.Length);
        var from = _shown.CaretToDisplay(start);
        var to = length <= 0 ? from : Math.Max(from, _shown.SelectionEndToDisplay(Math.Min(_source.Length, start + length)));
        Control.Document.Selection.SetRange(from, to);
    }

    /// <summary>Selects from source <paramref name="anchor"/> to <paramref name="active"/>,
    /// which keeps the moving end (a drag backwards selects from its end).</summary>
    public void SelectAnchored(int anchor, int active)
    {
        anchor = Math.Clamp(anchor, 0, _source.Length);
        active = Math.Clamp(active, 0, _source.Length);
        if (active >= anchor)
        {
            Select(anchor, active - anchor);
            return;
        }
        var from = _shown.CaretToDisplay(active);
        var to = Math.Max(from, _shown.SelectionEndToDisplay(anchor));
        Control.Document.Selection.SetRange(to, from);
    }

    public void SelectAll() => Control.Document.Selection.SetRange(0, _display.Length);

    public bool Focus(FocusState state) => Control.Focus(state);

    public Microsoft.UI.Xaml.Media.GeneralTransform TransformToVisual(UIElement? visual) => Control.TransformToVisual(visual);

    /// <summary>Like <see cref="TextBox.GetRectFromCharacterIndex"/> for a
    /// source index: the box of the shown character, as a zero-width edge.</summary>
    public Rect GetRectFromCharacterIndex(int index, bool trailingEdge)
    {
        var length = _display.Length;
        var shown = Math.Clamp(_shown.CaretToDisplay(Math.Clamp(index, 0, _source.Length)), 0, length);
        if (trailingEdge && shown >= length && length > 0) shown = length - 1;
        var range = Control.Document.GetRange(shown, Math.Min(shown + 1, length));
        range.GetRect(PointOptions.ClientCoordinates, out var rect, out _);
        return new Rect(trailingEdge ? rect.Right : rect.Left, rect.Top, 0, rect.Height);
    }

    /// <summary>The source offset of the caret position at a point (control coordinates).</summary>
    public int SourceAtPoint(Point point)
    {
        var range = Control.Document.GetRangeFromPoint(point, PointOptions.ClientCoordinates);
        return _shown.CaretToSource(Math.Clamp(range.StartPosition, 0, _display.Length));
    }

    /// <summary>The first line's baseline, from the top of the control.</summary>
    public double FirstBaseline()
    {
        var first = Control.Document.GetRange(0, Math.Min(1, _display.Length));
        first.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Baseline, PointOptions.ClientCoordinates, out var point);
        return point.Y;
    }

    /// <summary>Formats the next typed text (Bold… with nothing selected).</summary>
    public void HoldWrap(string open, string close)
    {
        _wrap = (open, close);
        _typing = null;
        _typingAt = DisplaySelection().Start;
    }

    /// <summary>Deletes the selection, keeping formatting around it closed.</summary>
    public void DeleteSelection()
    {
        var (start, end) = DisplaySelection();
        if (start == end) return;
        if (!_rich)
        {
            Commit(_source.Remove(start, end - start), start, null);
            return;
        }
        var result = InlineEditing.Replace(_source, start, end, string.Empty);
        Commit(result.Source, result.Caret, null);
    }

    /// <summary>Reports a programmatic text change now: a RichEditBox that
    /// was just created and isn't loaded yet may never raise TextChanged for it
    /// (Insert image into a line that wasn't being edited). A later report for
    /// the same text is skipped.</summary>
    public void NotifyChanged()
    {
        _reported = _source;
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Report()
    {
        if (_source == _reported) return;
        _reported = _source;
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');

    private void Render()
    {
        _shown = _rich ? InlineRendering.Of(_source) : InlineRendering.Plain(_source);
        _display = Normalize(_shown.Display);
    }

    /// <summary>Shows new source text (from the editor, not typing).</summary>
    private void Replace(string value)
    {
        _source = value;
        _typing = null;
        _wrap = null;
        _typingAt = -1;
        Render();
        ShowDocument();
    }

    /// <summary>Puts the shown text into the control when it differs.</summary>
    private void ShowDocument()
    {
        if (DocumentText() != _display)
        {
            _updating = true;
            try
            {
                Control.Document.SetText(TextSetOptions.None, _display);
            }
            finally
            {
                _updating = false;
            }
        }
        Restyle();
    }

    private string DocumentText()
    {
        Control.Document.GetText(TextGetOptions.None, out var text);
        return _paragraphMark && text.EndsWith('\r') ? text[..^1] : text;
    }

    private (int Start, int End) DisplaySelection()
    {
        var selection = Control.Document.Selection;
        var length = _display.Length;
        return (Math.Clamp(selection.StartPosition, 0, length), Math.Clamp(selection.EndPosition, 0, length));
    }

    /// <summary>
    /// Sizes the control to its laid-out text. Left to itself the control
    /// eases into a new height over a quarter of a second (a line wrapping, a
    /// heading's size), sliding the blocks below and clipping the new line
    /// meanwhile; the Mac's text view takes its new height at once. The
    /// document knows the final extent as soon as the text changes.
    /// </summary>
    private void FitHeight()
    {
        if (Control.ActualWidth <= 0 || Control.XamlRoot is null) return;
        var document = Control.Document;
        document.GetRange(0, _display.Length + (_paragraphMark ? 1 : 0)).GetRect(PointOptions.ClientCoordinates, out var extent, out _);
        if (extent.Height <= 0) return;
        var padding = Control.Padding.Top + Control.Padding.Bottom + Control.BorderThickness.Top + Control.BorderThickness.Bottom;
        // Rounded up to whole device pixels, as the control's own layout rounds its height.
        var scale = Control.XamlRoot.RasterizationScale;
        var height = Math.Ceiling((extent.Bottom + padding) * scale - 0.01) / scale;
        if (!double.IsNaN(Control.Height) && Math.Abs(Control.Height - height) <= 0.01) return;
        var first = double.IsNaN(Control.Height);
        Control.Height = height;
        if (!first) HeightChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The text took more or fewer lines (typing, a new width).</summary>
    public event EventHandler? HeightChanged;

    private bool _fitPending;

    private void FitHeightSoon()
    {
        if (_fitPending) return;
        _fitPending = true;
        Control.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            _fitPending = false;
            FitHeight();
        });
    }

    private void OnTextChanged(object sender, RoutedEventArgs e)
    {
        // Text an input method is composing changes the height too.
        FitHeight();
        if (_updating) return;
        var now = DocumentText();
        // Formatting also raises TextChanged; only text changes count. An
        // input method's text is taken when its composition ends.
        if (now == _display)
        {
            Report();
            return;
        }
        if (_composing) return;
        ApplyTyping(now);
    }

    /// <summary>Turns a change the user made to the shown text into a change of the source.</summary>
    private void ApplyTyping(string now)
    {
        var old = _display;
        var caret = Math.Clamp(Control.Document.Selection.StartPosition, 0, now.Length);
        // The changed stretch ends at the caret where it can (typing "a" after "a").
        var suffix = 0;
        var maxSuffix = Math.Min(old.Length, now.Length - caret);
        while (suffix < maxSuffix && old[^(suffix + 1)] == now[^(suffix + 1)]) suffix++;
        var prefix = 0;
        var maxPrefix = Math.Min(old.Length, now.Length) - suffix;
        while (prefix < maxPrefix && old[prefix] == now[prefix]) prefix++;
        var start = prefix;
        var end = old.Length - suffix;
        var inserted = now[prefix..(now.Length - suffix)];
        if (!_rich)
        {
            Commit(_source.Remove(start, end - start).Insert(start, inserted), start + inserted.Length, null);
            return;
        }
        var pending = start == end && start == _typingAt;
        var result = InlineEditing.Replace(_source, start, end, inserted, pending ? _typing : null, pending ? _wrap : null);
        Commit(result.Source, result.Caret, result.Typing);
    }

    /// <summary>Takes new source from an edit of the shown text and reports it.</summary>
    private void Commit(string source, int caret, InlineEditing.Typing? typing)
    {
        _source = source;
        Render();
        _updating = true;
        try
        {
            if (DocumentText() != _display) Control.Document.SetText(TextSetOptions.None, _display);
            caret = Math.Clamp(caret, 0, _display.Length);
            Control.Document.Selection.SetRange(caret, caret);
        }
        finally
        {
            _updating = false;
        }
        _typing = typing;
        _wrap = null;
        _typingAt = typing is null ? -1 : caret;
        Restyle();
        Report();
        // The caret was placed with events held back; the block still hears of it.
        SelectionChanged?.Invoke(Control, new RoutedEventArgs());
    }

    private bool _restyleAfterLayout;

    /// <summary>The control hands a new font or colour to its text during its
    /// next layout pass, resetting the formatting; drawn again right after
    /// that pass, before the frame is shown (a heading typed with "# " showed
    /// one frame in the paragraph's face). RestyleSoon is the fallback.</summary>
    private void RestyleAfterLayout()
    {
        RestyleSoon();
        if (_restyleAfterLayout) return;
        _restyleAfterLayout = true;
        void Once(object? sender, object e)
        {
            Control.LayoutUpdated -= Once;
            _restyleAfterLayout = false;
            Restyle();
        }
        Control.LayoutUpdated += Once;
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

    /// <summary>Redraws the formatting and paragraph layout over the whole text.</summary>
    public void Restyle()
    {
        if (_composing) return;
        var document = Control.Document;
        var length = _display.Length;
        var baseColour = (Control.Foreground as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Black;
        var family = Control.FontFamily.Source.Split(',')[0].Trim();
        var weight = Control.FontWeight.Weight;
        _updating = true;
        document.BatchDisplayUpdates();
        try
        {
            var all = document.GetRange(0, length + (_paragraphMark ? 1 : 0));
            var format = all.CharacterFormat;
            format.Weight = weight;
            format.Italic = FormatEffect.Off;
            format.Underline = UnderlineType.None;
            format.Strikethrough = StrikeAll ? FormatEffect.On : FormatEffect.Off;
            format.ForegroundColor = baseColour;
            // The system font: XAML picks Segoe UI Variable's optical size for
            // the text size; RichEdit needs the face named.
            format.Name = family == FontFamily.XamlAutoFontFamily.Source ? AutoFace(Control.FontSize) : family;
            format.Hidden = FormatEffect.Off;
            // A key typed at the start of the text (or into an empty block) takes
            // the default format, drawn until the next restyle: name the face there too.
            var defaults = document.GetDefaultCharacterFormat();
            if (!string.Equals(defaults.Name, format.Name, StringComparison.OrdinalIgnoreCase))
            {
                defaults.Name = format.Name;
                document.SetDefaultCharacterFormat(defaults);
            }
            // A new font size reaches the document's default format but not text
            // already in it (a paragraph becoming a heading while typed).
            var size = document.GetDefaultCharacterFormat().Size;
            if (size > 0) format.Size = size;
            ApplyParagraph(all);
            if (length == 0) return;
            if (!_rich)
            {
                if (Spans is null) return;
                foreach (var span in Spans(_source))
                {
                    if (span.Length <= 0 || span.Start < 0 || span.Start + span.Length > length || span.Colour is not { } colour) continue;
                    document.GetRange(span.Start, span.Start + span.Length).CharacterFormat.ForegroundColor = colour;
                }
                return;
            }
            var start = 0;
            for (var index = 1; index <= length; index++)
            {
                if (index < length && _shown.Styles[index] == _shown.Styles[start]) continue;
                var style = _shown.Styles[start];
                if (style != InlineStyle.None) StyleRange(document.GetRange(start, index).CharacterFormat, style);
                start = index;
            }
        }
        finally
        {
            // The caret's own format (what the next key takes) keeps the face it was
            // loaded with; it takes the face of the text before it, as typing would.
            var selection = document.Selection;
            if (selection.Length == 0)
            {
                var at = Math.Clamp(selection.StartPosition, 0, length);
                var name = at > 0 ? document.GetRange(at - 1, at).CharacterFormat.Name
                    : family == FontFamily.XamlAutoFontFamily.Source ? AutoFace(Control.FontSize) : family;
                if (!string.IsNullOrEmpty(name) && !string.Equals(selection.CharacterFormat.Name, name, StringComparison.OrdinalIgnoreCase)) selection.CharacterFormat.Name = name;
            }
            document.ApplyDisplayUpdates();
            _updating = false;
            FitHeight();
            Restyled?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether the control draws the text as <see cref="Restyle"/>
    /// formats it (face of the first character, weight of the first bold one).</summary>
    internal bool IsStyled
    {
        get
        {
            if (_display.Length == 0) return true;
            var family = Control.FontFamily.Source.Split(',')[0].Trim();
            var face = family == FontFamily.XamlAutoFontFamily.Source ? AutoFace(Control.FontSize) : family;
            var first = Control.Document.GetRange(0, 1).CharacterFormat;
            if (_rich && _shown.Styles[0].HasFlag(InlineStyle.Code)) face = "Cascadia Mono";
            if (!string.Equals(first.Name, face, StringComparison.OrdinalIgnoreCase)) return false;
            // Text typed but not handled yet (TextChanged comes after the frame)
            // moves what follows the caret by its length; it is drawn as RichEdit formatted it.
            var typed = DocumentText().Length - _display.Length;
            var caret = Control.Document.Selection.StartPosition - Math.Max(0, typed);
            if (typed > 0 && caret > 0 && (!_rich || !_shown.Styles[Math.Min(caret, _shown.Styles.Count) - 1].HasFlag(InlineStyle.Code)))
            {
                var name = Control.Document.GetRange(caret, caret + typed).CharacterFormat.Name;
                if (!string.Equals(name, family == FontFamily.XamlAutoFontFamily.Source ? AutoFace(Control.FontSize) : family, StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (!_rich) return true;
            for (var index = 0; index < _display.Length; index++)
            {
                if (!_shown.Styles[index].HasFlag(InlineStyle.Bold)) continue;
                var at = index >= caret ? index + typed : index;
                return Control.Document.GetRange(at, at + 1).CharacterFormat.Weight == FontWeights.SemiBold.Weight;
            }
            return true;
        }
    }

    /// <summary>Test hook: the laid-out text's extent (whole range, and the end's bottom).</summary>
    internal string ExtentForTest
    {
        get
        {
            var length = _display.Length + (_paragraphMark ? 1 : 0);
            Control.Document.GetRange(0, length).GetRect(PointOptions.ClientCoordinates, out var all, out _);
            Control.Document.GetRange(_display.Length, _display.Length).GetRect(PointOptions.ClientCoordinates, out var end, out _);
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"all{all.Top:0.0}-{all.Bottom:0.0} end{end.Bottom:0.0}");
        }
    }

    /// <summary>The formatting was drawn again over the whole text.</summary>
    public event EventHandler? Restyled;

    internal static string AutoFace(double size) => size >= 20 ? "Segoe UI Variable Display" : size <= 11 ? "Segoe UI Variable Small" : "Segoe UI Variable Text";

    /// <summary>A run's formatting, as BlockRow.StyledRun displays it.</summary>
    private void StyleRange(ITextCharacterFormat character, InlineStyle style)
    {
        if (style.HasFlag(InlineStyle.Bold)) character.Weight = FontWeights.SemiBold.Weight;
        if (style.HasFlag(InlineStyle.Italic)) character.Italic = FormatEffect.On;
        if (style.HasFlag(InlineStyle.Strike)) character.Strikethrough = FormatEffect.On;
        var link = style.HasFlag(InlineStyle.Link) || style.HasFlag(InlineStyle.Image);
        if (style.HasFlag(InlineStyle.Underline) || link && !style.HasFlag(InlineStyle.WikiLink)) character.Underline = UnderlineType.Single;
        if (style.HasFlag(InlineStyle.Code)) character.Name = "Cascadia Mono";
        if (style.HasFlag(InlineStyle.Code) || link || style.HasFlag(InlineStyle.WikiLink)) character.ForegroundColor = AccentColour;
    }

    /// <summary>Line height, alignment and first-line indent like the
    /// displayed block's, so the text doesn't move when editing starts.</summary>
    private void ApplyParagraph(ITextRange all)
    {
        // RichEdit measures in points (3/4 of a pixel). The font size also
        // carries Windows' text size setting, but the displayed block's line
        // height and indent don't, so these use the plain factor (the text's
        // size/FontSize ratio made each line half a pixel taller than shown).
        const double points = 0.75;
        var paragraph = all.ParagraphFormat;
        // RichEdit places lines at whole logical pixels, the display at exact
        // multiples of the line height: the exact height keeps every line
        // within half a pixel of the display's instead of drifting.
        if (LineHeight > 0) paragraph.SetLineSpacing(LineSpacingRule.AtLeast, (float)(LineHeight * points));
        paragraph.Alignment = Justified ? ParagraphAlignment.Justify : ParagraphAlignment.Left;
        paragraph.SetIndents((float)(FirstLineIndent * points), 0, 0);
    }

    /// <returns>False when the copy was refused (the clipboard is unchanged).</returns>
    internal bool CopySource()
    {
        if (SelectionLength == 0) return false;
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        // Formatting or a link cut by the selection keeps its markers around the
        // selected part, as the Mac copies it (InlineMarkdown.Slice).
        var markdown = _rich
            ? InlineMarkdown.Slice(_source, SelectionStart, Math.Min(_source.Length, SelectionStart + SelectionLength))
            : SelectedText;
        markdown = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        package.SetText(markdown.Replace("\n", "\r\n", StringComparison.Ordinal));
        if (_rich && Enrich is { } enrich && !enrich(package, markdown)) return false;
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
        text = Normalize(text);
        var (start, end) = DisplaySelection();
        if (!_rich)
        {
            Commit(_source.Remove(start, end - start).Insert(start, text), start + text.Length, null);
            return;
        }
        var result = InlineEditing.Replace(_source, start, end, text);
        Commit(result.Source, result.Caret, null);
    }
}
