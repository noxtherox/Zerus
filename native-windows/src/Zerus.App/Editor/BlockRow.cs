using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Text;
using Zerus.Core.Editing;
using Block = Zerus.Core.Editing.Block;

namespace Zerus.App.Editor;

/// <summary>
/// One block of the note. Shows formatted inline Markdown while idle and
/// swaps in a borderless <see cref="EditBox"/> (the block's Markdown source
/// without its marker, with its inline formatting drawn and the syntax
/// dimmed) while being edited. Structural keys are forwarded to
/// <see cref="NoteEditor"/>, which owns the document.
/// </summary>
internal sealed partial class BlockRow : Grid
{
    internal static double BodySize => EditorStyle.BodySize;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private readonly NoteEditor _editor;
    private readonly Border _gutter = new() { Width = 28, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _content = new();
    private readonly TextBlock _languageLabel = new()
    {
        FontSize = 11,
        Opacity = 0.6,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 4, 10, 0),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly RichTextBlock _display = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false };
    private List<InlineRun> _runs = [];
    private readonly List<Run> _displayRuns = [];
    private EditBox? _textBox;
    private bool _syncingText;

    public BlockRow(NoteEditor editor, Block block)
    {
        _editor = editor;
        Block = block;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(_content, 1);
        Children.Add(_gutter);
        Children.Add(_content);
        SetColumn(_languageLabel, 1);
        Children.Add(_languageLabel);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => _editor.Preview.Hover(this, default, null, false);
        Refresh();
    }

    public Block Block { get; }

    public bool IsEditing => _textBox is not null;

    private int Index => _editor.IndexOf(this);

    /// <summary>Rebuilds the visuals after the block's kind or text changed.</summary>
    public void Refresh()
    {
        ApplyLayout();
        if (_textBox is null)
        {
            ShowDisplay();
        }
        else
        {
            StyleEditBox();
            SyncTextBox();
        }
    }

    private void ApplyLayout()
    {
        var block = Block;
        _gutter.Child = null;
        _gutter.Visibility = block.IsListItem ? Visibility.Visible : Visibility.Collapsed;
        _content.BorderThickness = new Thickness(0);
        _content.Padding = new Thickness(0);
        // Code blocks: Language…, Copy Code (MacCodeEditor's sheet), Turn into Text.
        _content.ContextFlyout = block.Kind == BlockKind.Code ? _editor.CodeMenu(this) : null;
        _content.Background = null;
        _content.CornerRadius = new CornerRadius(0);
        Margin = new Thickness(block.IsListItem ? block.Indent * 8 : 0, 0, 0, 0);
        var scale = EditorStyle.Scale;
        var after = block.IsListItem ? EditorStyle.ListItemSpacing : Math.Max(2 * scale, EditorStyle.ParagraphSpacing / 2);
        Padding = block.Kind switch
        {
            BlockKind.Heading => new Thickness(0, (block.HeadingLevel <= 2 ? 14 : 8) * scale + EditorStyle.HeadingSpacing, 0, 4 * scale),
            BlockKind.Code or BlockKind.Table => new Thickness(0, 6 * scale, 0, 6 * scale),
            BlockKind.Rule => new Thickness(0, 12 * scale, 0, 12 * scale),
            BlockKind.Paragraph or BlockKind.Quote => new Thickness(0, 2 * scale, 0, after),
            _ when block.IsListItem => new Thickness(0, 2 * scale, 0, after),
            _ => new Thickness(0, 2 * scale, 0, 2 * scale),
        };
        MinHeight = block.Kind == BlockKind.Blank ? 10 : 0;
        Height = block.Kind == BlockKind.Blank ? 10 : double.NaN;

        switch (block.Kind)
        {
            case BlockKind.Bullet:
                _gutter.Child = GutterText(block.Indent >= 4 ? "▪" : block.Indent >= 2 ? "◦" : "•");
                break;
            case BlockKind.Ordered:
                _gutter.Child = GutterText(block.ListMarker);
                break;
            case BlockKind.Task:
                var box = new CheckBox { IsChecked = block.IsChecked, MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(0, -5, 0, 0) };
                box.Click += (_, _) => _editor.ToggleTask(this);
                _gutter.Child = box;
                break;
            case BlockKind.Quote:
                _content.BorderThickness = new Thickness(3, 0, 0, 0);
                _content.BorderBrush = Brush("AccentFillColorDefaultBrush");
                _content.Padding = new Thickness(12, 0, 0, 0);
                break;
            case BlockKind.Code:
            case BlockKind.Table:
                _content.Background = Brush("SubtleFillColorSecondaryBrush");
                _content.CornerRadius = new CornerRadius(6);
                _content.Padding = new Thickness(12, 8, 12, 8);
                break;
        }
        // Lists, code and tables inside a quote keep the quote's bar (MacQuotedCards).
        BorderThickness = new Thickness(block.Quote.Length > 0 ? 3 : 0, 0, 0, 0);
        if (block.Quote.Length > 0)
        {
            BorderBrush = Brush("AccentFillColorDefaultBrush");
            Padding = new Thickness(12 + Margin.Left, Padding.Top, 0, Padding.Bottom);
            Margin = new Thickness(0);
        }
    }

    private static TextBlock GutterText(string text) => new()
    {
        Text = text,
        FontSize = BodySize,
        Foreground = Brush("TextFillColorSecondaryBrush"),
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(4, 0, 0, 0),
    };

    private void ShowDisplay()
    {
        var block = Block;
        if (block.Kind is BlockKind.Blank)
        {
            _content.Child = null;
            return;
        }
        if (block.Kind is BlockKind.Rule)
        {
            _content.Child = new Border { Height = 1, Background = Brush("DividerStrokeColorDefaultBrush") };
            return;
        }
        if (block.Kind is BlockKind.Table)
        {
            var start = _pendingCell;
            _pendingCell = null;
            _content.Child = TableView.Create(block.Text, this, start);
            return;
        }

        _display.Blocks.Clear();
        _displayRuns.Clear();
        StyleText(_display);
        var paragraph = new Paragraph();
        if (block.Kind == BlockKind.Code)
        {
            _runs = [new InlineRun(block.Text, InlineStyle.None, null, Enumerable.Range(0, block.Text.Length).ToArray())];
            if (block.Text.Length == 0)
            {
                var empty = new Run { Text = " " };
                _displayRuns.Add(empty);
                paragraph.Inlines.Add(empty);
            }
            else
            {
                // Lexical colours (MacCodeHighlight); the source is untouched.
                var position = 0;
                foreach (var (start, length, token) in CodeHighlight.Tokens(block.Text, CodeHighlight.FenceLanguage(block.Prefix)).Append((block.Text.Length, 0, CodeToken.Extra)))
                {
                    if (start > position)
                    {
                        var plain = new Run { Text = block.Text[position..start] };
                        _displayRuns.Add(plain);
                        paragraph.Inlines.Add(plain);
                    }
                    if (length > 0)
                    {
                        var (light, dark) = CodeHighlight.Colour(token);
                        var rgb = EditorStyle.Dark ? dark : light;
                        var coloured = new Run
                        {
                            Text = block.Text.Substring(start, length),
                            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
                        };
                        _displayRuns.Add(coloured);
                        paragraph.Inlines.Add(coloured);
                    }
                    position = Math.Max(position, start + length);
                }
            }
        }
        else
        {
            _runs = InlineMarkdown.Parse(block.Text);
            foreach (var inline in _runs)
            {
                var run = new Run { Text = inline.Text };
                if (inline.Style.HasFlag(InlineStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
                if (inline.Style.HasFlag(InlineStyle.Italic)) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (inline.Style.HasFlag(InlineStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
                if (inline.Style.HasFlag(InlineStyle.Underline)) run.TextDecorations |= TextDecorations.Underline;
                if (inline.Style.HasFlag(InlineStyle.Code))
                {
                    run.FontFamily = Mono;
                    run.Foreground = Brush("AccentTextFillColorPrimaryBrush");
                }
                if (inline.Style.HasFlag(InlineStyle.Link) || inline.Style.HasFlag(InlineStyle.WikiLink) || inline.Style.HasFlag(InlineStyle.Image))
                {
                    run.Foreground = Brush("AccentTextFillColorPrimaryBrush");
                    run.TextDecorations |= inline.Style.HasFlag(InlineStyle.WikiLink) ? TextDecorations.None : TextDecorations.Underline;
                }
                _displayRuns.Add(run);
                paragraph.Inlines.Add(run);
            }
            if (_runs.Count == 0)
            {
                // Keep a line's height so empty blocks can be clicked.
                var spacer = new Run { Text = "​" };
                paragraph.Inlines.Add(spacer);
            }
        }
        _display.Blocks.Add(paragraph);
        if (block.Kind == BlockKind.Task && block.IsChecked)
        {
            _display.Foreground = Brush("TextFillColorTertiaryBrush");
            _display.TextDecorations = TextDecorations.Strikethrough;
        }
        if (_display.Parent is Panel previous)
        {
            previous.Children.Remove(_display);
        }
        else if (_display.Parent is Border holder)
        {
            holder.Child = null;
        }

        // Language label, top right of code blocks (MacCodeBlock).
        var language = block.Kind == BlockKind.Code ? CodeHighlight.FenceLanguage(block.Prefix) : string.Empty;
        _languageLabel.Text = language;
        _languageLabel.Visibility = language.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var images = block.Kind == BlockKind.Code ? [] : _runs.Where(run => run.Style.HasFlag(InlineStyle.Image) && run.Target is { Length: > 0 }).ToList();
        if (images.Count == 0)
        {
            _content.Child = _display;
            return;
        }
        // A block that is only images shows just the pictures; mixed text
        // keeps its labels with the pictures underneath.
        var imageOnly = _runs.All(run => run.Style.HasFlag(InlineStyle.Image) || string.IsNullOrWhiteSpace(run.Text));
        var stack = new StackPanel { Spacing = 6 };
        if (!imageOnly)
        {
            stack.Children.Add(_display);
        }
        foreach (var run in images)
        {
            stack.Children.Add(ImagePreview(run));
        }
        _content.Child = stack;
    }

    private Border ImagePreview(InlineRun run)
    {
        var caption = run.Text.StartsWith("🖼 ", StringComparison.Ordinal) ? run.Text[3..] : run.Text;
        var host = new Border { HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 24 };
        if (_editor.Session is not { } session)
        {
            return host;
        }
        var start = run.SourceOffsets.Length > 0 ? run.SourceOffsets[0] : -1;
        var markup = ImageMarkup.Find(Block.Text).FirstOrDefault(found => found.Start == start).Image;
        if (markup is not null && Block.IsEditable)
        {
            // Edit image… (MacImageEditView): address, description, title, size.
            var menu = new MenuFlyout();
            var edit = new MenuFlyoutItem { Text = "Edit Image…" };
            edit.Click += async (_, _) => await _editor.EditImageAsync(this, start);
            menu.Items.Add(edit);
            host.ContextFlyout = menu;
        }
        _ = LoadImageAsync(host, run.Target!, caption, session, markup, start);
        return host;
    }

    private async Task LoadImageAsync(Border host, string reference, string caption, NoteSession session, ImageMarkup? markup, int start)
    {
        var image = await NoteImages.LoadAsync(reference, session);
        if (image is null)
        {
            host.Child = new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(6),
                Background = Brush("SubtleFillColorSecondaryBrush"),
                Child = new TextBlock
                {
                    Text = $"Image unavailable: {(caption is "image" or "" ? reference : caption)}",
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brush("TextFillColorTertiaryBrush"),
                },
            };
            AddRemoteRetry(host, reference, caption, session, markup, start);
            return;
        }
        var scale = host.XamlRoot?.RasterizationScale ?? 1;
        host.CornerRadius = new CornerRadius(6);
        var picture = new Image
        {
            Source = image.Bitmap,
            Stretch = Stretch.Uniform,
            // Screenshots are shown at their natural size (in device pixels), never upscaled.
            MaxWidth = Math.Max(image.PixelWidth / scale, 16),
            MaxHeight = 640,
        };
        if (markup is { Width: not null } or { Height: not null })
        {
            // A sized image (width/height in points, NativeImageMarkup.displaySize).
            var (width, height) = markup.DisplaySize(image.PixelWidth, image.PixelHeight);
            picture.MaxWidth = width * EditorStyle.Scale;
            picture.MaxHeight = height * EditorStyle.Scale;
            picture.Width = width * EditorStyle.Scale;
        }
        host.Child = picture;
        AttachResize(host, picture, image, markup, start);
        if (!string.IsNullOrWhiteSpace(caption) && caption != "image")
        {
            ToolTipService.SetToolTip(host, caption);
        }
        // Double-click opens the zoomable viewer (MacZoomableImageView).
        host.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            new ImageViewerWindow(image, caption is "image" or "" ? "Image" : caption).Show();
        };
    }

    private void StyleText(FrameworkElement element)
    {
        var block = Block;
        var (size, weight) = block.Kind == BlockKind.Heading
            ? (block.HeadingLevel switch { 1 => 28.0, 2 => 22.0, 3 => 18.0, _ => 16.0 } * EditorStyle.Scale, FontWeights.SemiBold)
            : (BodySize, FontWeights.Normal);
        var family = block.Kind is BlockKind.Code or BlockKind.Table ? Mono : EditorStyle.Family;
        if (block.Kind is BlockKind.Code or BlockKind.Table) size = 13.5 * EditorStyle.Scale;
        Brush foreground = block.Kind == BlockKind.Quote || (block.Quote.Length > 0 && block.IsListItem) ? Brush("TextFillColorSecondaryBrush") : Brush("TextFillColorPrimaryBrush");
        switch (element)
        {
            case RichTextBlock rich:
                rich.FontSize = size;
                rich.FontWeight = weight;
                rich.FontFamily = family;
                rich.Foreground = foreground;
                rich.TextDecorations = TextDecorations.None;
                rich.LineHeight = size * (block.Kind is BlockKind.Code or BlockKind.Table ? 1.5 : EditorStyle.LineHeight);
                // Presentation only (MacTypography.style): justify body text, indent root paragraphs.
                rich.TextAlignment = EditorStyle.Justified && block.Kind is BlockKind.Paragraph or BlockKind.Quote || EditorStyle.Justified && block.IsListItem
                    ? TextAlignment.Justify
                    : TextAlignment.Left;
                rich.TextIndent = block.Kind == BlockKind.Paragraph && !block.IsListItem ? EditorStyle.FirstLineIndent : 0;
                break;
            case RichEditBox box:
                box.FontSize = size;
                box.FontWeight = weight;
                box.FontFamily = family;
                box.Foreground = foreground;
                break;
        }
    }

    /// <summary>Styles the text being edited and redraws its inline formatting.</summary>
    private void StyleEditBox()
    {
        if (_textBox is not { } box) return;
        StyleText(box.Control);
        box.SetForeground(box.Control.Foreground);
        box.MarkerColour = Colour(Brush("TextFillColorTertiaryBrush"));
        box.AccentColour = Colour(Brush("AccentTextFillColorPrimaryBrush"));
        box.HideMarkers = Block.Kind is not (BlockKind.Code or BlockKind.Table);
        box.Spans = Block.Kind switch
        {
            BlockKind.Code => CodeSpans,
            BlockKind.Table => null,
            _ => EditBox.InlineSpans,
        };
        box.Restyle();
    }

    /// <summary>The brush's colour made opaque over the page (rich text
    /// colours have no transparency).</summary>
    private static Windows.UI.Color Colour(Brush brush)
    {
        var colour = (brush as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Gray;
        if (colour.A == 255) return colour;
        var page = EditorStyle.Dark ? (byte)0x20 : (byte)0xFF;
        byte Mix(byte value) => (byte)((value * colour.A + page * (255 - colour.A)) / 255);
        return Windows.UI.Color.FromArgb(255, Mix(colour.R), Mix(colour.G), Mix(colour.B));
    }

    /// <summary>Code being edited keeps its lexical colours (MacCodeHighlight).</summary>
    private List<EditSpan> CodeSpans(string text)
    {
        text = text.Replace('\r', '\n');
        var spans = new List<EditSpan>();
        foreach (var (start, length, token) in CodeHighlight.Tokens(text, CodeHighlight.FenceLanguage(Block.Prefix)))
        {
            var (light, dark) = CodeHighlight.Colour(token);
            var rgb = EditorStyle.Dark ? dark : light;
            spans.Add(new EditSpan(start, length, InlineStyle.None, false, Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)));
        }
        return spans;
    }

    // ---- Editing ----

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_textBox is null && IsDown(VirtualKey.Shift) && _editor.ExtendSelectionTo(this))
        {
            e.Handled = true;
            return;
        }
        if (_textBox is not null || !Block.IsEditable || Block.Kind == BlockKind.Table)
        {
            // Table cells handle their own clicks (TableView).
            return;
        }
        var caret = Block.Text.Length;
        if (_display.Parent is not null && IsWithin(_display, _content))
        {
            var point = e.GetCurrentPoint(_display).Position;
            if (point.X >= 0 && point.Y >= 0 && point.X <= _display.ActualWidth && point.Y <= _display.ActualHeight)
            {
                var position = _display.GetPositionFromPoint(point);
                var display = DisplayOffset(position);
                if (display >= 0)
                {
                    var link = LinkAt(display);
                    if (link is not null)
                    {
                        e.Handled = true;
                        _editor.FollowLink(link.Value.Target, link.Value.IsWiki);
                        return;
                    }
                    caret = Block.Kind == BlockKind.Code ? display : InlineMarkdown.SourceOffset(_runs, display);
                }
            }
        }
        e.Handled = true;
        BeginEdit(caret);
    }

    /// <summary>Hovering a note link shows its preview (MacNotePreview).</summary>
    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_textBox is not null || _display.Parent is null || Block.Kind is BlockKind.Code or BlockKind.Table)
        {
            return;
        }
        var point = e.GetCurrentPoint(_display).Position;
        (string Target, bool IsWiki)? link = null;
        if (point.X >= 0 && point.Y >= 0 && point.X <= _display.ActualWidth && point.Y <= _display.ActualHeight)
        {
            var display = DisplayOffset(_display.GetPositionFromPoint(point));
            if (display >= 0) link = LinkAt(display);
        }
        _editor.Preview.Hover(_display, point, link?.Target, link?.IsWiki ?? false);
    }

    private int DisplayOffset(TextPointer position)
    {
        var displayStart = 0;
        for (var index = 0; index < _displayRuns.Count; index++)
        {
            var run = _displayRuns[index];
            if (position.Offset >= run.ContentStart.Offset && position.Offset <= run.ContentEnd.Offset)
            {
                return displayStart + Math.Min(position.Offset - run.ContentStart.Offset, run.Text.Length);
            }
            displayStart += run.Text.Length;
        }
        return _displayRuns.Count == 0 ? 0 : displayStart;
    }

    private (string Target, bool IsWiki)? LinkAt(int displayOffset)
    {
        var start = 0;
        foreach (var run in _runs)
        {
            if (displayOffset < start + run.Text.Length)
            {
                // Clicking an image label edits its Markdown, like clicking the preview.
                return run.Target is { Length: > 0 } target && !run.Style.HasFlag(InlineStyle.Image)
                    ? (target, run.Style.HasFlag(InlineStyle.WikiLink))
                    : null;
            }
            start += run.Text.Length;
        }
        return null;
    }

    /// <summary>Shows the text box and places the caret (clamped).</summary>
    public void BeginEdit(int caret)
    {
        if (!Block.IsEditable)
        {
            return;
        }
        if (_textBox is null)
        {
            var multiline = Block.Kind is BlockKind.Code or BlockKind.Table;
            _textBox = new EditBox(multiline);
            foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            {
                _textBox.Control.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            _textBox.Control.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
            _textBox.Control.Resources["TextControlThemePadding"] = new Thickness(0);
            SyncTextBox();
            StyleEditBox();
            _textBox.TextChanged += OnTextChanged;
            _textBox.Control.PreviewKeyDown += OnPreviewKeyDown;
            _textBox.Control.LostFocus += OnLostFocus;
            _textBox.Paste += OnPaste;
            _textBox.SelectionChanged += OnSelectionChanged;
            _content.Child = _textBox.Control;
        }
        var target = Math.Clamp(caret, 0, _textBox.Text.Length);
        _textBox.Focus(FocusState.Programmatic);
        _textBox.Select(target, 0);
        _editor.NoteEditing(this);
        _editor.RememberCaret(this, target, 0);
    }

    public void SelectAllText() => _textBox?.SelectAll();

    /// <summary>Test hook: copies the selection as Ctrl+C would.</summary>
    internal void CopySelectionForTest() => _textBox?.CopySource();

    /// <summary>Selects part of the text being edited (clamped).</summary>
    public void SelectRange(int start, int length)
    {
        if (_textBox is null) return;
        start = Math.Clamp(start, 0, _textBox.Text.Length);
        _textBox.Select(start, Math.Clamp(length, 0, _textBox.Text.Length - start));
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_textBox is not null) _editor.RememberCaret(this, _textBox.SelectionStart, _textBox.SelectionLength);
    }

    /// <summary>Inline formatting from the toolbar or a shortcut.</summary>
    internal void Format(string name)
    {
        if (_textBox is null || Block.Kind is BlockKind.Code or BlockKind.Table) return;
        switch (name)
        {
            case "bold": Wrap("**"); break;
            case "italic": Wrap("*"); break;
            case "underline": Wrap("<u>", "</u>"); break;
            case "code": Wrap("`"); break;
            case "link": InsertLink(); break;
            case "noteLink":
                // The link picker: suggestions for the selection (MacMarkdown showNoteLinks).
                if (_textBox is not null) _editor.Completion.ShowManual(_textBox);
                break;
        }
    }

    /// <summary>Replaces the selection with <paramref name="text"/>.</summary>
    internal void InsertAtSelection(string text)
    {
        if (_textBox is null) return;
        InsertText(text);
    }

    /// <summary>Replaces a range of the text being edited with <paramref name="text"/>.</summary>
    internal void InsertAt(int start, int length, string text)
    {
        if (_textBox is null) BeginEdit(start);
        if (_textBox is null) return;
        SelectRange(start, length);
        InsertText(text);
    }

    private (int Row, int Column)? _pendingCell;

    /// <summary>Replaces this table's Markdown (one undo step) and optionally
    /// starts editing a cell of the re-rendered grid.</summary>
    internal void ReportProblem(string message) => _editor.ReportProblem(message);

    internal void ReplaceTable(string markdown, (int Row, int Column)? editCell)
    {
        _pendingCell = editCell;
        if (markdown == Block.Text)
        {
            Refresh();
            return;
        }
        _editor.ReplaceBlockText(this, markdown);
    }

    // ---- Find in note ----

    /// <summary>The text as displayed (formatting removed), or null for
    /// blocks without searchable text (tables, rules, blanks).</summary>
    public string? DisplayText =>
        _content.Child == _display || (_display.Parent is not null && IsWithin(_display, _content))
            ? string.Concat(_runs.Select(run => run.Text))
            : null;

    /// <summary>Highlights matches (display offsets); the current one uses the accent colour.</summary>
    public void Highlight(IReadOnlyList<(int Start, int Length, bool Current)> matches)
    {
        _display.TextHighlighters.Clear();
        if (matches.Count == 0) return;
        var accent = Application.Current.Resources.TryGetValue("SystemAccentColor", out var value) && value is Windows.UI.Color color ? color : Microsoft.UI.Colors.Orange;
        var other = new TextHighlighter { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x60, 0xFF, 0xD7, 0x00)) };
        var current = new TextHighlighter { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA0, accent.R, accent.G, accent.B)) };
        foreach (var (start, length, isCurrent) in matches)
        {
            (isCurrent ? current : other).Ranges.Add(new TextRange { StartIndex = start, Length = length });
        }
        _display.TextHighlighters.Add(other);
        _display.TextHighlighters.Add(current);
    }

    /// <summary>The source range of a displayed match when the source holds
    /// exactly that text (no formatting inside it), else null.</summary>
    public (int Start, int Length)? SourceSpan(int displayStart, int length)
    {
        if (length <= 0) return null;
        var start = Block.Kind == BlockKind.Code ? displayStart : InlineMarkdown.SourceOffset(_runs, displayStart);
        var last = Block.Kind == BlockKind.Code ? displayStart + length - 1 : InlineMarkdown.SourceOffset(_runs, displayStart + length - 1);
        var span = (start, last - start + 1);
        var display = DisplayText;
        return display is not null && last >= start && last < Block.Text.Length
            && string.CompareOrdinal(Block.Text, start, display, displayStart, length) == 0 && span.Item2 == length
            ? span
            : null;
    }

    public void EndEdit()
    {
        if (_textBox is null)
        {
            return;
        }
        _editor.Completion.Close();
        _textBox.TextChanged -= OnTextChanged;
        _textBox.Control.PreviewKeyDown -= OnPreviewKeyDown;
        _textBox.Control.LostFocus -= OnLostFocus;
        _textBox.Paste -= OnPaste;
        _textBox.SelectionChanged -= OnSelectionChanged;
        _textBox = null;
        ShowDisplay();
    }

    /// <summary>The caret within the block's text, or 0 when not editing.</summary>
    public int Caret => _textBox?.SelectionStart ?? 0;

    public void SetSelected(bool selected)
    {
        if (selected)
        {
            var accent = Application.Current.Resources.TryGetValue("SystemAccentColor", out var value) && value is Windows.UI.Color color
                ? color
                : Microsoft.UI.Colors.SteelBlue;
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x48, accent.R, accent.G, accent.B));
        }
        else
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    /// <summary>Multi-line text pasted into a line block becomes blocks
    /// (paragraphs, list items…) instead of being squashed onto one line.</summary>
    private async void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        if (_textBox is null || Block.Kind is BlockKind.Code or BlockKind.Table)
        {
            return;
        }
        e.Handled = true;
        await _editor.PasteAsync(this, _textBox.SelectionStart, _textBox.SelectionLength, matchStyle: false);
    }

    /// <summary>Encodes the clipboard bitmap as PNG into the vault's assets
    /// folder and returns its Markdown (MacClipboard.image).</summary>
    internal static async Task<string?> PastedImageAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, NoteSession session)
    {
        try
        {
            var reference = await content.GetBitmapAsync();
            using var source = await reference.OpenReadAsync();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(source);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
            using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            var bytes = new byte[output.Size];
            output.Seek(0);
            using (var reader = new Windows.Storage.Streams.DataReader(output))
            {
                await reader.LoadAsync((uint)output.Size);
                reader.ReadBytes(bytes);
            }
            var path = await Task.Run(() => session.ImportAsset("Image.png", bytes));
            return "![Image](" + path + ")";
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            App.Log(error);
            return null;
        }
    }

    private void SyncTextBox()
    {
        if (_textBox is null || _textBox.Text.Replace("\r", "\n", StringComparison.Ordinal) == Block.Text)
        {
            return;
        }
        _syncingText = true;
        _textBox.Text = Block.Text;
        _syncingText = false;
    }

    private void OnLostFocus(object sender, RoutedEventArgs e)
    {
        // Focus moving to a flyout or the window deactivating keeps editing state.
        if (FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused && IsWithin(focused, this))
        {
            return;
        }
        EndEdit();
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current == ancestor) return true;
        }
        return false;
    }

    private void OnTextChanged(object? sender, EventArgs e)
    {
        if (_syncingText || _textBox is null)
        {
            return;
        }
        var caret = _textBox.SelectionStart;
        var kindChanged = _editor.TextEdited(this, _textBox.Text, caret, out var shift);
        if (kindChanged)
        {
            ApplyLayout();
            SyncTextBox();
            StyleEditBox();
            _textBox.Select(Math.Clamp(caret + shift, 0, _textBox.Text.Length), 0);
        }
        if (Block.Kind is not (BlockKind.Code or BlockKind.Table))
        {
            _editor.Completion.Update(_textBox);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_textBox is null)
        {
            return;
        }
        if (_editor.Completion.Key(e.Key))
        {
            e.Handled = true;
            return;
        }
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var multiline = Block.Kind is BlockKind.Code or BlockKind.Table;
        var caret = _textBox.SelectionStart;
        var noSelection = _textBox.SelectionLength == 0;
        var length = _textBox.Text.Length;

        switch (e.Key)
        {
            case VirtualKey.Z when ctrl && !shift:
                e.Handled = true;
                _editor.Undo(this);
                break;
            case VirtualKey.Y when ctrl:
            case VirtualKey.Z when ctrl && shift:
                e.Handled = true;
                _editor.Redo(this);
                break;
            case VirtualKey.A when ctrl && _textBox.SelectionLength == length:
                // Second Ctrl+A (or in an empty block): select every block.
                e.Handled = true;
                _editor.SelectAll();
                break;
            case VirtualKey.Up when shift && caret == 0 && OnFirstLine():
                e.Handled = true;
                _editor.SelectFrom(this, -1);
                break;
            case VirtualKey.Down when shift && caret + _textBox.SelectionLength == length && OnLastLine():
                e.Handled = true;
                _editor.SelectFrom(this, 1);
                break;
            case VirtualKey.Enter when ctrl && shift && Block.Kind == BlockKind.Task:
                // Toggle Checklist Item.
                e.Handled = true;
                _editor.ToggleTask(this);
                break;
            case VirtualKey.V when ctrl && shift && IsDown(VirtualKey.Menu) && !multiline:
                // Paste and Match Style (Ctrl+Shift+Alt+V): plain text only.
                e.Handled = true;
                _ = _editor.PasteAsync(this, caret, _textBox.SelectionLength, matchStyle: true);
                break;
            case VirtualKey.E when ctrl && !shift && !multiline:
                // Inline code.
                e.Handled = true;
                Wrap("`");
                break;
            case VirtualKey.Enter when !multiline && !shift:
                e.Handled = true;
                if (!noSelection) DeleteSelection();
                _editor.Split(this, _textBox.SelectionStart);
                break;
            case VirtualKey.Enter when multiline && ctrl:
                e.Handled = true;
                _editor.FocusNext(this);
                break;
            case VirtualKey.Back when noSelection && caret == 0 && !multiline:
            case VirtualKey.Back when noSelection && caret == 0 && multiline && length == 0:
                e.Handled = true;
                _editor.MergeBackward(this);
                break;
            case VirtualKey.Tab when Block.IsListItem:
                e.Handled = true;
                _editor.Indent(this, outdent: shift, caret);
                break;
            case VirtualKey.Tab when multiline && !shift:
                e.Handled = true;
                InsertText("    ");
                break;
            case VirtualKey.Up when noSelection && OnFirstLine():
                e.Handled = true;
                _editor.FocusPrevious(this);
                break;
            case VirtualKey.Down when noSelection && OnLastLine():
                e.Handled = true;
                _editor.FocusNext(this);
                break;
            case VirtualKey.Left when noSelection && caret == 0 && !shift:
                e.Handled = true;
                _editor.FocusPrevious(this);
                break;
            case VirtualKey.Right when noSelection && caret == length && !shift:
                e.Handled = true;
                _editor.FocusNext(this);
                break;
            case VirtualKey.B when ctrl && !multiline:
                e.Handled = true;
                Wrap("**");
                break;
            case VirtualKey.I when ctrl && !multiline:
                e.Handled = true;
                Wrap("*");
                break;
            case VirtualKey.U when ctrl && !multiline:
                // Underline has no Markdown syntax; the Apple apps write HTML <u>.
                e.Handled = true;
                Wrap("<u>", "</u>");
                break;
            case VirtualKey.K when ctrl && !multiline:
                e.Handled = true;
                InsertLink();
                break;
            // Left Alt only: AltGr (reported as Ctrl+Alt) types characters such as @ on many layouts.
            case >= VirtualKey.Number0 and <= VirtualKey.Number6 when ctrl && IsDown(VirtualKey.LeftMenu) && !IsDown(VirtualKey.RightMenu) && !multiline:
                e.Handled = true;
                _editor.SetParagraphStyle(this, e.Key - VirtualKey.Number0, caret);
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                EndEdit();
                break;
        }
    }

    internal static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private bool OnFirstLine()
    {
        var box = _textBox!;
        if (box.Text.Length == 0) return true;
        var caret = box.GetRectFromCharacterIndex(Math.Min(box.SelectionStart, box.Text.Length - 1), box.SelectionStart >= box.Text.Length);
        var first = box.GetRectFromCharacterIndex(0, false);
        return caret.Top <= first.Top + 1;
    }

    private bool OnLastLine()
    {
        var box = _textBox!;
        if (box.Text.Length == 0) return true;
        var caret = box.GetRectFromCharacterIndex(Math.Min(box.SelectionStart, box.Text.Length - 1), box.SelectionStart >= box.Text.Length);
        var last = box.GetRectFromCharacterIndex(box.Text.Length - 1, true);
        return caret.Top >= last.Top - 1;
    }

    private void DeleteSelection()
    {
        var box = _textBox!;
        var start = box.SelectionStart;
        box.Text = box.Text.Remove(start, box.SelectionLength);
        box.Select(start, 0);
    }

    private void InsertText(string text)
    {
        var box = _textBox!;
        var start = box.SelectionStart;
        box.Text = box.Text.Remove(start, box.SelectionLength).Insert(start, text);
        box.Select(start + text.Length, 0);
    }

    private void Wrap(string marker, string? closing = null)
    {
        closing ??= marker;
        var box = _textBox!;
        var start = box.SelectionStart;
        var selected = box.SelectedText;
        // Wrapping an already wrapped selection removes the markers again.
        var text = box.Text;
        if (start >= marker.Length && start + selected.Length + closing.Length <= text.Length
            && text.AsSpan(start - marker.Length, marker.Length).SequenceEqual(marker)
            && text.AsSpan(start + selected.Length, closing.Length).SequenceEqual(closing))
        {
            box.Text = text.Remove(start + selected.Length, closing.Length).Remove(start - marker.Length, marker.Length);
            box.Select(start - marker.Length, selected.Length);
            return;
        }
        box.Text = text.Remove(start, box.SelectionLength).Insert(start, marker + selected + closing);
        box.Select(start + marker.Length, selected.Length);
    }

    /// <summary>Ctrl+K: wraps the selection as <c>[text](url)</c>, using a
    /// URL on the clipboard when there is one, and selects the part to type.</summary>
    private async void InsertLink()
    {
        var box = _textBox!;
        var start = box.SelectionStart;
        var selected = box.SelectedText;
        var url = string.Empty;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                var text = (await content.GetTextAsync()).Trim();
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" && !text.Contains(' ', StringComparison.Ordinal))
                {
                    url = text;
                }
            }
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
        }
        if (_textBox != box)
        {
            return;
        }
        var link = $"[{selected}]({url})";
        box.Text = box.Text.Remove(start, box.SelectionLength).Insert(start, link);
        if (selected.Length == 0)
        {
            box.Select(start + 1, 0);
        }
        else if (url.Length == 0)
        {
            box.Select(start + selected.Length + 3, 0);
        }
        else
        {
            box.Select(start + link.Length, 0);
        }
    }

    internal static Brush Brush(string key) =>
        EditorStyle.Override(key)
            ?? (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Gray));
}
