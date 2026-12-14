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
/// swaps in a borderless <see cref="EditBox"/> while being edited, which
/// shows the same formatted text laid out the same way (MacRichEditor: the
/// Markdown syntax is never shown), so the text stays where it was.
/// Structural keys are forwarded to <see cref="NoteEditor"/>, which owns
/// the document.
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

    /// <summary>The display's place in the row, shared with the text box drawn
    /// over it: the face while idle, the editor while editing.</summary>
    private readonly Grid _textHost = new();

    /// <summary>
    /// The face: a text box that draws an idle block's text, laid over the
    /// display (which keeps the layout, clicks and highlights, its own text
    /// made invisible). RichEdit places lines a pixel differently from XAML
    /// text, so the editor is that same box and starting to edit moves
    /// nothing. Built for the visible blocks first (NoteEditor.BuildFaces).
    /// </summary>
    private EditBox? _face;

    /// <summary>The display's text is invisible (a shown face draws it).</summary>
    private bool _ghost;

    /// <summary>A face never sizes the row: the display does.</summary>
    private static readonly Thickness FaceMargin = new(0, 0, 0, -10000);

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

    public Block Block { get; private set; }

    /// <summary>Takes over a block with the same kind and text (undo and redo
    /// restore blocks as new objects), keeping the row's face and layout.</summary>
    internal void Rebind(Block block)
    {
        var same = block.Kind == Block.Kind && block.Source == Block.Source && block.Indent == Block.Indent;
        Block = block;
        if (!same) Refresh();
    }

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
            Realign();
        }
    }

    private void ApplyLayout()
    {
        var block = Block;
        _gutter.Child = null;
        _gutter.Visibility = block.IsListItem ? Visibility.Visible : Visibility.Collapsed;
        _content.BorderThickness = new Thickness(0);
        _content.Padding = new Thickness(0);
        // Code blocks: Edit Code… (MacCodeEditor's sheet), Copy Code, Turn into Text.
        _content.ContextFlyout = block.Kind == BlockKind.Code ? _editor.CodeMenu(this) : null;
        _content.Background = null;
        _content.CornerRadius = new CornerRadius(0);
        // A table's card hugs its columns instead of spanning the note (MacRichTable).
        _content.HorizontalAlignment = block.Kind == BlockKind.Table ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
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
        var blankHeight = block.Kind == BlockKind.Blank ? _editor.BlankRowHeight(block) : 0;
        MinHeight = blankHeight;
        Height = block.Kind == BlockKind.Blank ? blankHeight : double.NaN;

        switch (block.Kind)
        {
            case BlockKind.Bullet:
                _gutter.Child = BulletMarker(block.Indent);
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

    /// <summary>PR #57 (<c>drawListBullets</c>): draws bullets optically centred
    /// on the line's cap height instead of relying on font glyph baselines.</summary>
    private static FrameworkElement BulletMarker(int indent)
    {
        var diameter = Math.Max(4.0, Math.Round(BodySize * 0.36));
        var lineHeight = BodySize * EditorStyle.LineHeight;
        // Cap height sits slightly above the vertical midpoint of the line box.
        var top = Math.Max(0, Math.Round((lineHeight - diameter) * 0.48));
        var brush = Brush("TextFillColorSecondaryBrush");
        FrameworkElement shape = indent >= 4
            ? new Microsoft.UI.Xaml.Shapes.Rectangle { Width = diameter, Height = diameter, Fill = brush, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, top, 0, 0) }
            : indent >= 2
                ? new Microsoft.UI.Xaml.Shapes.Ellipse { Width = diameter, Height = diameter, Stroke = brush, StrokeThickness = 1.25, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, top, 0, 0) }
                : new Microsoft.UI.Xaml.Shapes.Ellipse { Width = diameter, Height = diameter, Fill = brush, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, top, 0, 0) };
        return shape;
    }

    private static TextBlock GutterText(string text) => new()
    {
        Text = text,
        FontSize = BodySize,
        Foreground = Brush("TextFillColorSecondaryBrush"),
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(4, 0, 0, 0),
    };

    /// <summary>PR #59 (<c>drawTitlePlaceholder</c>): empty first-block H1 draws
    /// an "Untitled" hint outside the text storage, selection, clipboard and undo.</summary>
    private bool IsTitlePlaceholder =>
        Block.Kind == BlockKind.Heading && Block.HeadingLevel == 1 && Block.Quote.Length == 0
        && Block.Text.Length == 0 && _editor.IsFirstBlock(Block);

    private static SolidColorBrush TitlePlaceholderBrush()
    {
        var baseColor = Colour(Brush("TextFillColorPrimaryBrush"));
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)Math.Round(baseColor.A * 0.45), baseColor.R, baseColor.G, baseColor.B));
    }

    private void ShowDisplay()
    {
        var block = Block;
        if (!UsesFace) DropFace();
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

        BuildDisplay();
        AttachDisplay();
        if (_face is { } face)
        {
            // The text or style may have changed (undo, a theme, a new kind).
            face.Load(Block.Text);
            StyleBox(face);
            AlignFaceAfterLayout(face);
        }
    }

    /// <summary>Blocks whose text a face draws: editable rich text.</summary>
    private bool UsesFace => Block.IsEditable && !_editor.ReadOnly
        && Block.Kind is not (BlockKind.Code or BlockKind.Table or BlockKind.Rule or BlockKind.Blank);

    /// <summary>Whether the row still needs a face (NoteEditor.BuildFaces).</summary>
    internal bool NeedsFace => _face is null && _textBox is null && UsesFace && _textHost.Parent is not null;

    /// <summary>Whether a face draws (or is about to draw) the row's text.</summary>
    internal bool HasFace => _face is not null;

    /// <summary>Gives up the face of a row far off screen, bounding a long
    /// note's memory (a face is a text box, about 0.4 MB); the display draws
    /// the text again until the row comes near and gets a new one.</summary>
    internal void ReleaseFace()
    {
        if (_face is null) return;
        DropFace();
        BuildDisplay();
    }

    /// <summary>Lays a face over the displayed text; it shows once styled.
    /// False when the display isn't laid out yet.</summary>
    internal bool EnsureFace()
    {
        if (!NeedsFace) return false;
        if (!ReferenceEquals(_display.Parent, _textHost) || _display.ActualHeight <= 0) return false;
        var face = NewBox(multiline: false);
        face.Load(Block.Text);
        _face = face;
        StyleBox(face);
        face.Control.IsHitTestVisible = false;
        face.Control.IsTabStop = false;
        face.Control.Opacity = 0;
        face.Control.Margin = FaceMargin;
        _textHost.Children.Add(face.Control);
        AlignWithDisplay(face, _display.BaselineOffset, _display.ActualHeight, slot: false);
        ShowFaceWhenStyled(face);
        return true;
    }

    /// <summary>A new box draws its text unformatted until it has loaded and
    /// restyled; the display shows meanwhile, then the face takes over.</summary>
    private void ShowFaceWhenStyled(EditBox face)
    {
        var loaded = false;
        var timer = DispatcherQueue.CreateTimer();
        void Show()
        {
            timer.Stop();
            face.Restyled -= OnRestyled;
            face.Control.Loaded -= OnLoaded;
            if (_face != face || face.Control.Opacity > 0) return;
            face.Control.UpdateLayout();
            face.Control.Opacity = 1;
            _ghost = true;
            BuildDisplay();
        }
        void OnLoaded(object sender, RoutedEventArgs e) => loaded = true;
        void OnRestyled(object? sender, EventArgs e)
        {
            if (loaded) Show();
        }
        face.Control.Loaded += OnLoaded;
        face.Restyled += OnRestyled;
        timer.Interval = TimeSpan.FromMilliseconds(400);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Show();
        timer.Start();
    }

    /// <summary>Shows a face laid out in this layout pass at once if it can be
    /// styled now, so the displayed text is never drawn before it (a note
    /// opening, rows scrolled into view). False leaves it to ShowFaceWhenStyled.</summary>
    internal bool ShowFaceNow()
    {
        if (_face is not { } face || face.Control.Opacity > 0 || face.Control.ActualHeight <= 0) return false;
        face.Restyle();
        if (!face.IsStyled) return false;
        face.Control.Opacity = 1;
        _ghost = true;
        BuildDisplay();
        return true;
    }

    /// <summary>Aligns the face with the display once it has laid out again.</summary>
    private void AlignFaceAfterLayout(EditBox face)
    {
        void Once(object? sender, object e)
        {
            face.Control.LayoutUpdated -= Once;
            if (_face == face && ReferenceEquals(_display.Parent, _textHost) && _display.ActualHeight > 0)
            {
                AlignWithDisplay(face, _display.BaselineOffset, _display.ActualHeight, slot: false);
            }
        }
        face.Control.LayoutUpdated += Once;
    }

    /// <summary>Removes the face; the display draws its text again (rebuilt by the caller).</summary>
    private void DropFace()
    {
        if (_face is not { } face) return;
        _face = null;
        _ghost = false;
        _textHost.Children.Remove(face.Control);
    }

    /// <summary>Fills the display with the block's formatted text in its current style.</summary>
    private void BuildDisplay()
    {
        var block = Block;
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
                var run = StyledRun(inline);
                _displayRuns.Add(run);
                paragraph.Inlines.Add(run);
            }
            if (_runs.Count == 0)
            {
                if (IsTitlePlaceholder)
                {
                    paragraph.Inlines.Add(new Run { Text = "Untitled", Foreground = TitlePlaceholderBrush() });
                }
                else
                {
                    // Keep a line's height so empty blocks can be clicked.
                    var spacer = new Run { Text = "​" };
                    paragraph.Inlines.Add(spacer);
                }
            }
        }
        if (_ghost && _face is not null)
        {
            // The face draws the text; the display keeps its layout and highlights.
            var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _display.Foreground = clear;
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is Run run) run.Foreground = clear;
            }
        }
        _display.Blocks.Add(paragraph);
    }

    /// <summary>Shows the built display (with the block's pictures under it).</summary>
    private void AttachDisplay()
    {
        var block = Block;
        // Detach the display from its previous host. Parent is null once that
        // host has left the live tree (editing swapped in the text box), yet
        // the element is still its child, so the image stack is tracked and
        // emptied explicitly; re-adding it otherwise crashes the app.
        _imageStack?.Children.Clear();
        _imageStack = null;
        // Editing ended while the display covered or measured the text box.
        _display.Width = double.NaN;
        DetachDisplay();
        DetachHost();
        _textHost.Children.Insert(0, _display);

        // Language label, top right of code blocks (MacCodeBlock).
        var language = block.Kind == BlockKind.Code ? CodeHighlight.FenceLanguage(block.Prefix) : string.Empty;
        _languageLabel.Text = language;
        _languageLabel.Visibility = language.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var images = block.Kind == BlockKind.Code ? [] : _runs.Where(run => run.Style.HasFlag(InlineStyle.Image) && run.Target is { Length: > 0 }).ToList();
        if (images.Count == 0)
        {
            _content.Child = _textHost;
            return;
        }
        // A block that is only images shows just the pictures; mixed text
        // keeps its labels with the pictures underneath.
        var imageOnly = _runs.All(run => run.Style.HasFlag(InlineStyle.Image) || string.IsNullOrWhiteSpace(run.Text));
        var stack = new StackPanel { Spacing = 6 };
        if (!imageOnly)
        {
            stack.Children.Add(_textHost);
        }
        // Pictures already shown are kept (loading them again would leave a
        // gap for a moment each time editing the block ends).
        var previous = _previews;
        _previews = [];
        foreach (var run in images)
        {
            var key = PreviewKey(run);
            if (!previous.Remove(key, out var preview) || preview.Tag is not NoteImage) preview = ImagePreview(run);
            _previews[key] = preview;
            stack.Children.Add(preview);
        }
        _imageStack = stack;
        _content.Child = stack;
    }

    /// <summary>Takes the display out of whatever holds it.</summary>
    private void DetachDisplay()
    {
        if (_display.Parent is Panel previous)
        {
            previous.Children.Remove(_display);
        }
        else if (_display.Parent is Border holder)
        {
            holder.Child = null;
        }
        if (ReferenceEquals(_content.Child, _display))
        {
            _content.Child = null;
        }
        // Parent is null while the host is out of the live tree (a blank row,
        // a merged block), yet the display is still its child or a canvas's in it.
        foreach (var canvas in _textHost.Children.OfType<Canvas>()) canvas.Children.Remove(_display);
        _textHost.Children.Remove(_display);
    }

    /// <summary>Takes the text host out of the row's content (or its image stack).</summary>
    private void DetachHost()
    {
        if (_textHost.Parent is Panel panel)
        {
            panel.Children.Remove(_textHost);
        }
        if (ReferenceEquals(_content.Child, _textHost))
        {
            _content.Child = null;
        }
    }

    /// <summary>The stack holding the display above its image previews, if any.</summary>
    private StackPanel? _imageStack;

    /// <summary>The image previews shown, by what they show (PreviewKey).</summary>
    private Dictionary<(string Target, string Caption, int Start, ImageMarkup? Markup), Border> _previews = [];

    private (string Target, string Caption, int Start, ImageMarkup? Markup) PreviewKey(InlineRun run)
    {
        var start = run.SourceOffsets.Length > 0 ? run.SourceOffsets[0] : -1;
        var markup = ImageMarkup.Find(Block.Text).FirstOrDefault(found => found.Start == start).Image;
        // An image's menu depends on whether the note can be edited.
        return (run.Target!, run.Text + (_editor.ReadOnly ? "\u0001" : string.Empty), start, markup);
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
        // The Mac's image menu (MacMarkdown menu(for:)): Copy image, Reload image
        // (for web images), Expand image, then Edit image… and Remove image… in an editable note.
        var menu = new MenuFlyout();
        if (start >= 0)
        {
            var copy = new MenuFlyoutItem { Text = "Copy Image" };
            copy.Click += (_, _) => _editor.CopyImage(this, start);
            menu.Items.Add(copy);
        }
        if (RemoteImages.IsRemote(run.Target!))
        {
            // Reload image (MacMarkdown retryMenuImage): always offered for web
            // images, loaded or not; the in-memory copy is dropped first.
            var reload = new MenuFlyoutItem { Text = "Reload Image" };
            var reference = run.Target!;
            reload.Click += (_, _) =>
            {
                RemoteImages.Forget(reference);
                _previews.Clear();
                Refresh();
            };
            menu.Items.Add(reload);
        }
        var expand = new MenuFlyoutItem { Text = "Expand Image", IsEnabled = false };
        expand.Click += (_, _) =>
        {
            // Opened after the menu closes (a window can't be created inside its click).
            if (host.Tag is NoteImage loaded) DispatcherQueue.TryEnqueue(() => new ImageViewerWindow(loaded, caption is "image" or "" ? "Image" : caption).Show());
        };
        menu.Items.Add(expand);
        menu.Opening += (_, _) => expand.IsEnabled = host.Tag is NoteImage;
        if (markup is not null && Block.IsEditable && !_editor.ReadOnly)
        {
            // Edit image… (MacImageEditView): address, description, title, size.
            var edit = new MenuFlyoutItem { Text = "Edit Image…" };
            edit.Click += async (_, _) => await _editor.EditImageAsync(this, start);
            menu.Items.Add(edit);
            var remove = new MenuFlyoutItem { Text = "Remove Image…" };
            remove.Click += async (_, _) => await _editor.RemoveImageAsync(this, start);
            menu.Items.Add(remove);
        }
        host.ContextFlyout = menu;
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
        host.Tag = image;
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
        // Double-click opens Edit image… as on the Mac (MacMarkdown image double
        // click); a read-only note opens the zoomable viewer (Expand Image) instead.
        async Task Open()
        {
            if (markup is not null && Block.IsEditable && _editor.Session is not null && !_editor.ReadOnly)
            {
                await _editor.EditImageAsync(this, start);
                return;
            }
            new ImageViewerWindow(image, caption is "image" or "" ? "Image" : caption).Show();
        }
        _imageDoubleClick = Open;
        _imageExpand = () => new ImageViewerWindow(image, caption is "image" or "" ? "Image" : caption).Show();
        host.DoubleTapped += async (_, e) =>
        {
            e.Handled = true;
            await Open();
        };
    }

    private void StyleText(FrameworkElement element)
    {
        var block = Block;
        var (size, weight) = block.HeadingLevel > 0
            ? (block.HeadingLevel switch { 1 => 28.0, 2 => 22.0, 3 => 18.0, _ => 16.0 } * EditorStyle.Scale, FontWeights.SemiBold)
            : (BodySize, FontWeights.Normal);
        var family = block.Kind is BlockKind.Code or BlockKind.Table ? Mono : EditorStyle.Family;
        if (block.Kind is BlockKind.Code or BlockKind.Table) size = 13.5 * EditorStyle.Scale;
        Brush foreground = block.Kind == BlockKind.Task && block.IsChecked
            ? Brush("TextFillColorTertiaryBrush")
            : block.Kind == BlockKind.Quote || (block.Quote.Length > 0 && block.IsListItem) ? Brush("TextFillColorSecondaryBrush") : Brush("TextFillColorPrimaryBrush");
        // Presentation only (MacTypography.style): justify body text, indent root
        // paragraphs. The text box being edited is laid out the same way.
        var lineHeight = size * (block.Kind is BlockKind.Code or BlockKind.Table ? 1.5 : EditorStyle.LineHeight);
        var justified = EditorStyle.Justified && (block.Kind is BlockKind.Paragraph or BlockKind.Quote || block.IsListItem);
        var indent = block.Kind == BlockKind.Paragraph && !block.IsListItem ? EditorStyle.FirstLineIndent : 0;
        var crossedOut = block.Kind == BlockKind.Task && block.IsChecked;
        switch (element)
        {
            case RichTextBlock rich:
                rich.FontSize = size;
                rich.FontWeight = weight;
                rich.FontFamily = family;
                rich.Foreground = foreground;
                rich.TextDecorations = crossedOut ? TextDecorations.Strikethrough : TextDecorations.None;
                rich.LineHeight = lineHeight;
                rich.TextAlignment = justified ? TextAlignment.Justify : TextAlignment.Left;
                rich.TextIndent = indent;
                break;
            case RichEditBox box:
                box.FontSize = size;
                box.FontWeight = weight;
                box.FontFamily = family;
                box.Foreground = foreground;
                if (_textBox is { } edit && edit.Control == box)
                {
                    edit.LineHeight = lineHeight;
                    edit.Justified = justified;
                    edit.FirstLineIndent = indent;
                    edit.StrikeAll = crossedOut;
                }
                break;
        }
    }

    /// <summary>Styles the text being edited and redraws its inline formatting.</summary>
    private void StyleEditBox()
    {
        if (_textBox is { } box) StyleBox(box);
    }

    /// <summary>A borderless text box without the theme's padding and height.</summary>
    private EditBox NewBox(bool multiline)
    {
        var box = new EditBox(multiline) { Enrich = _editor.AddFragment };
        Adopt(box);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
        {
            box.Control.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        box.Control.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.Control.Resources["TextControlThemePadding"] = new Thickness(0);
        // The theme's 32px minimum would make a one-line block taller while edited.
        box.Control.Resources["TextControlThemeMinHeight"] = 0.0;
        // Sized by its text (EditBox.FitHeight), from the top of its slot.
        box.Control.VerticalAlignment = VerticalAlignment.Top;
        return box;
    }

    private void StyleBox(EditBox box)
    {
        StyleText(box.Control);
        box.SetForeground(box.Control.Foreground);
        box.AccentColour = Colour(Brush("AccentTextFillColorPrimaryBrush"));
        box.Spans = Block.Kind == BlockKind.Code ? CodeSpans : null;
        box.Rich = Block.Kind is not (BlockKind.Code or BlockKind.Table);
        box.Control.PlaceholderText = IsTitlePlaceholder ? "Untitled" : string.Empty;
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
        _startedByPress = false;
        if (_textBox is null && IsDown(VirtualKey.Shift) && _editor.ExtendSelectionTo(this, SourceOffsetAt(e)))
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
                    if (link is not null && e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
                    {
                        // The link menu instead of following the link.
                        e.Handled = true;
                        if (Block.Kind != BlockKind.Code && LinkMenu(InlineMarkdown.SourceOffset(_runs, display), point) is { } menu)
                        {
                            menu.ShowAt(_display, point);
                        }
                        return;
                    }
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
        // The text box never saw this press: a drag selects through NoteEditor (SelectInBox).
        _startedByPress = _textBox is not null;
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

    /// <summary>A displayed run with its inline formatting (blocks and table cells).</summary>
    internal static Run StyledRun(InlineRun inline)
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
        return run;
    }

    /// <summary>Test hook: the text shown for the block, with its list marker.</summary>
    internal string ShownTextForTest => (_gutter.Child is TextBlock { Text: { Length: > 0 } marker } ? marker + " " : string.Empty) + string.Concat(_runs.Select(run => run.Text));

    /// <summary>Follows a link clicked in a table cell (TableView).</summary>
    internal void FollowLink(string target, bool isWiki) => _editor.FollowLink(target, isWiki);

    /// <summary>The note is read-only (in the Trash).</summary>
    internal bool ReadOnly => _editor.ReadOnly;

    /// <summary>The table cell being edited in place, if any (TableView.Edit):
    /// formatting commands apply to it (MacRichTable renderTableCell).</summary>
    internal TextBox? CellEditor { get; set; }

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
        if (!Block.IsEditable || _editor.ReadOnly)
        {
            return;
        }
        if (_textBox is null && _face is { } face && face.Control.Opacity > 0 && ReferenceEquals(_display.Parent, _textHost) && _display.ActualHeight > 0)
        {
            // The face drawing the text becomes the editor: nothing is redrawn.
            _face = null;
            _ghost = false;
            _textBox = face;
            Wire(face);
            face.Control.IsHitTestVisible = true;
            face.Control.IsTabStop = true;
            // It takes the display's slot in the layout as the display leaves (AlignWithDisplay),
            // read after layout: a block refreshed just before (undo, a merge) isn't laid out yet.
            UpdateLayout();
            var height = _display.ActualHeight;
            if (XamlRoot?.RasterizationScale is > 0 and var scale) height = Math.Ceiling(height * scale - 0.01) / scale;
            face.Control.Margin = new Thickness(0, 0, 0, -(face.Control.ActualHeight - height));
            AlignWithDisplay(face, _display.BaselineOffset, _display.ActualHeight);
            DetachDisplay();
        }
        else if (_textBox is null)
        {
            // A face not shown yet is replaced by a new box (shown once styled).
            DropFace();
            var multiline = Block.Kind is BlockKind.Code or BlockKind.Table;
            _textBox = NewBox(multiline);
            // Where the displayed text sits, read while it is still laid out.
            (double Baseline, double Height, double Width)? shown =
                ReferenceEquals(_display.Parent, _textHost) && _textHost.Parent is not null && _display.ActualHeight > 0
                    ? (_display.BaselineOffset, _display.ActualHeight, _display.ActualWidth)
                    : null;
            _textBox.Load(Block.Text);
            StyleEditBox();
            Wire(_textBox);
            // In the displayed text's place (the text host), where the display
            // can also be laid out beside it (CoverWhileLoading, Realign); a
            // block's pictures stay under it.
            var host = _textHost;
            if (host.Parent is null)
            {
                if (_content.Child is StackPanel pictures) pictures.Children.Insert(0, host);
                else _content.Child = host;
            }
            host.Children.Add(_textBox.Control);
            if (shown is { } metrics)
            {
                AlignWithDisplay(_textBox, metrics.Baseline, metrics.Height);
                CoverWhileLoading(_textBox, host, metrics.Width);
            }
            else
            {
                // Never laid out (a new block): measure the display beside the box.
                DetachDisplay();
                Realign();
            }
        }
        var target = Math.Clamp(caret, 0, _textBox!.Text.Length);
        _textBox.Focus(FocusState.Programmatic);
        _textBox.Select(target, 0);
        _editor.NoteEditing(this);
        _editor.RememberCaret(this, target, 0);
    }

    /// <summary>Connects a text box that starts editing the block (EndEdit disconnects it).</summary>
    private void Wire(EditBox box)
    {
        box.TextChanged += OnTextChanged;
        box.Control.PreviewKeyDown += OnPreviewKeyDown;
        box.Control.AddHandler(UIElement.KeyDownEvent, KeepLineKeys, handledEventsToo: true);
        box.Control.AddHandler(UIElement.PointerPressedEvent, BreakTypingOnPress, handledEventsToo: true);
        box.Control.LostFocus += OnLostFocus;
        box.Paste += OnPaste;
        box.SelectionChanged += OnSelectionChanged;
    }

    /// <summary>Handlers a text box keeps for its life (as the editor or a face).</summary>
    private void Adopt(EditBox box)
    {
        // A line more or less: the display's lines round differently, so its height is read again.
        box.HeightChanged += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () =>
        {
            if (_textBox != box) return;
            Realign(now: true);
            // A line more at the bottom of the view is shown in the same frame.
            _editor.KeepInView(this);
        });
        box.SelectionChanged += (_, _) =>
        {
            if (_textBox == box) _editor.RememberSelection(box.SelectedText);
        };
        AddLinkCommands(box);
    }

    /// <summary>
    /// RichEdit puts a line's extra height above its text and XAML below it,
    /// and they read the font's metrics differently, so the same text would
    /// sit a pixel or two lower in the text box. The box is drawn moved so
    /// its first baseline is the displayed one (<paramref name="baseline"/>)
    /// and takes the displayed text's <paramref name="height"/> in the layout,
    /// so neither the text nor the blocks below move when editing starts or
    /// the block's style changes. Settled over the first layout passes, while
    /// the box restyles, until the text is edited.
    /// </summary>
    private void AlignWithDisplay(EditBox box, double baseline, double height, bool slot = true)
    {
        var version = ++_alignVersion;
        var text = Block.Text;
        var passes = 0;
        // The display's slot in the layout: its height rounded up to whole device pixels.
        if (XamlRoot?.RasterizationScale is > 0 and var scale) height = Math.Ceiling(height * scale - 0.01) / scale;
        void Measure(object? sender, object e)
        {
            // A face (slot false) is drawn in place but never sizes the row.
            if ((slot ? _textBox != box : _face != box) || version != _alignVersion || Block.Text != text || ++passes > 30)
            {
                box.Control.LayoutUpdated -= Measure;
                return;
            }
            if (box.Control.ActualHeight <= 0) return;
            var top = box.FirstBaseline() - baseline;
            // Compared after layout rounding, so the blocks below stay put too.
            var taller = box.Control.ActualHeight - height;
            if (Math.Abs(top) > 12 || Math.Abs(taller) > 12) return;
            // Drawn higher without moving the layout (a fractional margin would be rounded).
            if (box.Control.RenderTransform is not TranslateTransform shift) box.Control.RenderTransform = shift = new TranslateTransform();
            if (Math.Abs(shift.Y + top) > 0.05) shift.Y = -top;
            if (slot && Math.Abs(box.Control.Margin.Bottom + taller) > 0.01) box.Control.Margin = new Thickness(0, 0, 0, -taller);
        }
        box.Control.LayoutUpdated += Measure;
    }

    private int _alignVersion;

    /// <summary>
    /// Aligns the text box again for the block's current style (a paragraph
    /// typed into a heading, Backspace into a paragraph, a new block): the
    /// display is built in that style and laid out unseen beside the box, at
    /// its width, to read where its text would sit.
    /// </summary>
    private void Realign(bool now = false)
    {
        if (_textBox is not { } box || box.Control.Parent is not Grid host) return;
        ++_alignVersion;
        var measurer = new Canvas { IsHitTestVisible = false, Opacity = 0 };
        if (now && box.Control.ActualWidth > 0)
        {
            // Measured at once, so the correction is drawn with the change.
            BuildDisplay();
            DetachDisplay();
            _display.Width = box.Control.ActualWidth;
            measurer.Children.Add(_display);
            host.Children.Add(measurer);
            measurer.UpdateLayout();
            var (shownBaseline, shownHeight) = (_display.BaselineOffset, _display.ActualHeight);
            measurer.Children.Clear();
            _display.Width = double.NaN;
            host.Children.Remove(measurer);
            if (shownHeight > 0) AlignWithDisplay(box, shownBaseline, shownHeight);
            return;
        }
        var passes = 0;
        void Done()
        {
            box.Control.LayoutUpdated -= Measured;
            if (ReferenceEquals(_display.Parent, measurer))
            {
                measurer.Children.Clear();
                _display.Width = double.NaN;
            }
            host.Children.Remove(measurer);
        }
        void Measured(object? sender, object e)
        {
            if (_textBox != box || ++passes > 30)
            {
                Done();
                return;
            }
            if (box.Control.ActualWidth <= 0) return;
            if (measurer.Parent is null)
            {
                BuildDisplay();
                DetachDisplay();
                _display.Width = box.Control.ActualWidth;
                measurer.Children.Add(_display);
                host.Children.Add(measurer);
                return;
            }
            if (!ReferenceEquals(_display.Parent, measurer))
            {
                Done();
                return;
            }
            if (_display.ActualHeight <= 0) return;
            var baseline = _display.BaselineOffset;
            var height = _display.ActualHeight;
            Done();
            AlignWithDisplay(box, baseline, height);
        }
        box.Control.LayoutUpdated += Measured;
    }

    /// <summary>
    /// A new text box draws its text unformatted until it has loaded, taken
    /// the focus and restyled (EditBox.RestyleSoon), so it starts hidden, with
    /// the displayed text drawn over it (on a canvas, at its laid-out
    /// <paramref name="width"/>, so only the box sizes the row), and shows
    /// once styled and aligned.
    /// </summary>
    private void CoverWhileLoading(EditBox box, Grid host, double width)
    {
        var cover = new Canvas { IsHitTestVisible = false };
        DetachDisplay();
        _display.Width = width;
        cover.Children.Add(_display);
        box.Control.Opacity = 0;
        host.Children.Add(cover);

        var loaded = false;
        var focused = false;
        var timer = DispatcherQueue.CreateTimer();
        void Reveal()
        {
            timer.Stop();
            box.Restyled -= OnRestyled;
            box.Control.Loaded -= OnLoaded;
            box.Control.GotFocus -= OnGotFocus;
            if (_textBox != box) return;
            // Settle the alignment (AlignWithDisplay) before the swap is drawn.
            box.Control.UpdateLayout();
            if (ReferenceEquals(_display.Parent, cover))
            {
                cover.Children.Clear();
                _display.Width = double.NaN;
            }
            host.Children.Remove(cover);
            box.Control.Opacity = 1;
        }
        void OnLoaded(object sender, RoutedEventArgs e) => loaded = true;
        // GotFocus is raised after the focus moved (asynchronously); the
        // focused visual state re-applies the font, so wait for the event.
        void OnGotFocus(object sender, RoutedEventArgs e) => focused = true;
        void OnRestyled(object? sender, EventArgs e)
        {
            // Loading and focusing both reset the formatting; wait for the restyle after them.
            if (loaded && focused) Reveal();
        }
        box.Control.Loaded += OnLoaded;
        box.Control.GotFocus += OnGotFocus;
        box.Restyled += OnRestyled;
        // Never left hidden (an IME composition holds the restyle back).
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Reveal();
        timer.Start();
        // Usually it can be laid out and styled at once and shown in the first
        // frame (a block split off with Enter); the events above are the fallback.
        box.Control.UpdateLayout();
        box.Restyle();
        if (box.IsStyled) Reveal();
    }

    public void SelectAllText() => _textBox?.SelectAll();

    /// <summary>Test hook: the text box's font size and RichEdit's (points), and the box's height.</summary>
    internal string EditMetricsForTest => _textBox is { } box
        ? $"font {box.Control.FontSize} rich {box.Control.Document.GetRange(0, 1).CharacterFormat.Size} {box.Control.Document.GetRange(0, 1).CharacterFormat.Name} default {box.Control.Document.GetDefaultCharacterFormat().Name} family {box.Control.FontFamily.Source} box {box.Control.ActualHeight} margin {box.Control.Margin.Top},{box.Control.Margin.Bottom} shift {(box.Control.RenderTransform as TranslateTransform)?.Y} display {_display.ActualHeight} opacity {box.Control.Opacity}"
        : string.Empty;

    /// <summary>Test hook: the tops of the text's lines (row coordinates), from
    /// the text box while editing, else from the display.</summary>
    internal string LineTopsForTest()
    {
        var tops = new List<double>();
        for (var offset = 0; offset <= Block.Text.Length; offset++)
        {
            if (OffsetRect(offset, this) is not { } rect) continue;
            if (tops.Count == 0 || rect.Top > tops[^1] + 2) tops.Add(rect.Top);
        }
        return string.Join(" ", tops.Select(top => top.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
    }

    internal void RealignForTest(bool now) => Realign(now);

    private bool _startedByPress;

    /// <summary>Whether the last pointer press started editing (and is
    /// cleared): the text box missed that press, so it cannot drag-select.</summary>
    internal bool TakeStartedByPress()
    {
        var started = _startedByPress;
        _startedByPress = false;
        return started;
    }

    /// <summary>Selects from source offset <paramref name="anchor"/> to the
    /// text at a point (in <paramref name="relativeTo"/>'s coordinates), as the
    /// text box's own drag would.</summary>
    internal void SelectInBox(int anchor, Windows.Foundation.Point point, UIElement relativeTo)
    {
        if (_textBox is not { } box) return;
        var local = relativeTo.TransformToVisual(box.Control).TransformPoint(point);
        box.SelectAnchored(anchor, Math.Clamp(box.SourceAtPoint(local), 0, box.Text.Length));
    }

    /// <summary>Test hook: what one rendered frame shows of the row (NoteEditor "frames").</summary>
    internal string FrameForTest(UIElement relativeTo)
    {
        var top = TransformToVisual(relativeTo).TransformPoint(default).Y;
        string kind;
        double baseline;
        if (_textBox is { } box && box.Control.Opacity > 0 && box.Control.Parent is not null)
        {
            kind = (box.IsStyled ? "b" : "!") + string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"[{box.ExtentForTest} pt{box.Control.Document.GetRange(0, 1).CharacterFormat.Size:0.00}/{box.Control.Document.GetDefaultCharacterFormat().Size:0.00} h{box.Control.ActualHeight:0.0} m{box.Control.Margin.Bottom:0.0} s{(box.Control.RenderTransform as TranslateTransform)?.Y ?? 0:0.0} f{box.Control.FontSize:0}]");
            baseline = box.Control.TransformToVisual(this).TransformPoint(default).Y + box.FirstBaseline();
        }
        else if (_face is { } face && face.Control.Opacity > 0 && face.Control.Parent is not null)
        {
            kind = (face.IsStyled ? "f" : "F!") + (_ghost ? string.Empty : "+d");
            baseline = face.Control.TransformToVisual(this).TransformPoint(default).Y + face.FirstBaseline();
        }
        else if (_display.Parent is not null && _display.ActualHeight > 0)
        {
            kind = "d";
            baseline = _display.TransformToVisual(this).TransformPoint(default).Y + _display.BaselineOffset;
        }
        else
        {
            kind = "-";
            baseline = 0;
        }
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kind}{baseline:0.0}@{top:0.0}+{ActualHeight:0.0}");
    }

    /// <summary>Test hook: one key typed into the text box ("&lt;" Backspace, "~" Ctrl+B).</summary>
    internal void TypeForTest(char key)
    {
        if (_textBox is null) return;
        switch (key)
        {
            case '<' when _textBox.SelectionLength == 0 && _textBox.SelectionStart == 0:
                _editor.MergeBackward(this);
                break;
            case '<':
                _textBox.Control.Document.Selection.Delete(Microsoft.UI.Text.TextRangeUnit.Character, -1);
                break;
            case '~':
                Format("bold");
                break;
            default:
                _textBox.Control.Document.Selection.TypeText(key.ToString());
                break;
        }
    }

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
                if (_textBox is { } box)
                {
                    var start = box.SelectionStart;
                    var length = box.SelectionLength;
                    var text = Block.Text;
                    var rect = box.GetRectFromCharacterIndex(Math.Max(0, Math.Min(start + length, box.Text.Length) - 1), trailingEdge: true);
                    // The link replaces the selection, unless the block changed meanwhile.
                    bool Unchanged() => Block.Text == text && _editor.IndexOf(this) >= 0;
                    _editor.Completion.ShowManual(box.Control, rect, length > 0 ? box.SelectedText : string.Empty,
                        link =>
                        {
                            if (Unchanged()) InsertAt(start, length, link);
                        },
                        () =>
                        {
                            if (!Unchanged()) return;
                            BeginEdit(start);
                            SelectRange(start, length);
                        });
                }
                break;
        }
    }

    /// <summary>Continue After Code or Table from this row (a table cell's Ctrl+Enter).</summary>
    internal void ContinueAfter() => _editor.ContinueAfter(this);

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
        _textBox is null && (_content.Child == _display || (_display.Parent is not null && IsWithin(_display, _content)))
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

    /// <summary>The source range of a displayed match (formatting inside it
    /// included), or null when it can't be replaced (an image, a table).</summary>
    public (int Start, int Length)? SourceSpan(int displayStart, int length)
    {
        if (length <= 0 || DisplayText is not { } display || displayStart + length > display.Length) return null;
        if (Block.Kind == BlockKind.Code)
        {
            return displayStart + length <= Block.Text.Length ? (displayStart, length) : null;
        }
        return TextFind.SourceRange(Block.Text, displayStart, length) is var (start, end) ? (start, end - start) : null;
    }

    public void EndEdit()
    {
        if (_textBox is null)
        {
            return;
        }
        // The link picker stays open: its search field took the focus.
        _editor.Completion.CloseSuggestions();
        var box = _textBox;
        box.TextChanged -= OnTextChanged;
        box.Control.PreviewKeyDown -= OnPreviewKeyDown;
        box.Control.RemoveHandler(UIElement.KeyDownEvent, KeepLineKeys);
        box.Control.RemoveHandler(UIElement.PointerPressedEvent, BreakTypingOnPress);
        box.Control.LostFocus -= OnLostFocus;
        box.Paste -= OnPaste;
        box.SelectionChanged -= OnSelectionChanged;
        _textBox = null;
        // A canvas still covering or measuring the box (CoverWhileLoading, Realign).
        foreach (var canvas in _textHost.Children.OfType<Canvas>().ToList())
        {
            canvas.Children.Clear();
            _textHost.Children.Remove(canvas);
        }
        _display.Width = double.NaN;
        if (UsesFace && box.Rich && box.Control.Opacity > 0 && ReferenceEquals(box.Control.Parent, _textHost))
        {
            // The box goes on drawing the text as the block's face: nothing is redrawn.
            if (box.Control.FocusState != FocusState.Unfocused) _editor.Focus(FocusState.Programmatic);
            box.Control.IsHitTestVisible = false;
            box.Control.IsTabStop = false;
            box.Control.Margin = FaceMargin;
            box.Select(box.SelectionStart, 0);
            DropFace();
            _face = box;
            _ghost = true;
        }
        else
        {
            _textHost.Children.Remove(box.Control);
        }
        ShowDisplay();
    }

    /// <summary>The caret within the block's text, or 0 when not editing.</summary>
    public int Caret => _textBox?.SelectionStart ?? 0;

    /// <summary>The length of the text box's selection, or 0 when not editing.</summary>
    public int SelectionLength => _textBox?.SelectionLength ?? 0;

    /// <summary>Highlights source text <paramref name="from"/>..<paramref name="to"/>
    /// in the displayed block (a text range spanning blocks); empty clears it.</summary>
    internal void HighlightText(int from, int to)
    {
        if (Block.Kind == BlockKind.Table)
        {
            HighlightTable(from, to);
            return;
        }
        _display.TextHighlighters.Clear();
        if (to <= from || _textBox is not null) return;
        var start = DisplayIndex(from);
        var end = DisplayIndex(to);
        if (end <= start) return;
        var accent = Application.Current.Resources.TryGetValue("SystemAccentColor", out var value) && value is Windows.UI.Color color
            ? color
            : Microsoft.UI.Colors.SteelBlue;
        var highlighter = new TextHighlighter
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x60, accent.R, accent.G, accent.B)),
            Foreground = _display.Foreground,
        };
        highlighter.Ranges.Add(new TextRange { StartIndex = start, Length = end - start });
        _display.TextHighlighters.Add(highlighter);
    }

    /// <summary>The displayed character for a source offset: the first one
    /// whose source is at or after it.</summary>
    private int DisplayIndex(int source)
    {
        var display = 0;
        foreach (var run in _runs)
        {
            for (var k = 0; k < run.SourceOffsets.Length && k < run.Text.Length; k++)
            {
                if (run.SourceOffsets[k] >= source) return display + k;
            }
            display += run.Text.Length;
        }
        return display;
    }

    /// <summary>The source offset under the pointer in a text block (the text
    /// box's when editing), or null.</summary>
    internal int? SourceOffsetAt(PointerRoutedEventArgs e)
    {
        if (!IsRangeEnd) return null;
        if (_textBox is { } box)
        {
            return Math.Clamp(box.SourceAtPoint(e.GetCurrentPoint(box.Control).Position), 0, Block.Text.Length);
        }
        if (Block.Kind == BlockKind.Table) return OffsetAtPoint(e.GetCurrentPoint(this).Position, this, strict: false);
        return _display.Parent is null ? null : OffsetAtPoint(e.GetCurrentPoint(_display).Position, _display, strict: false);
    }

    /// <summary>Whether a text range can end inside this block (text or code).</summary>
    private bool IsRangeEnd => Block.IsEditable && (Block.Kind is not (BlockKind.Table or BlockKind.Rule or BlockKind.Blank)
        || Block.Kind == BlockKind.Table && TableRange.Length(Block.Text) is not null);

    /// <summary>The source offset at <paramref name="point"/> (in
    /// <paramref name="relativeTo"/>'s coordinates) in the displayed text.
    /// Outside the text: null when <paramref name="strict"/>, else the
    /// nearest position (above is the start, below the end).</summary>
    internal int? OffsetAtPoint(Windows.Foundation.Point point, UIElement relativeTo, bool strict)
    {
        if (!IsRangeEnd) return null;
        if (Block.Kind == BlockKind.Table) return TableOffsetAt(point, relativeTo, strict);
        if (_textBox is not null || _display.Parent is null || _display.ActualHeight <= 0) return null;
        var local = ReferenceEquals(relativeTo, _display) ? point : relativeTo.TransformToVisual(_display).TransformPoint(point);
        if (local.Y < 0 || local.Y > _display.ActualHeight)
        {
            if (strict) return null;
            return local.Y < 0 ? 0 : Block.Text.Length;
        }
        var x = Math.Clamp(local.X, 0, Math.Max(0, _display.ActualWidth - 1));
        var display = DisplayOffset(_display.GetPositionFromPoint(new Windows.Foundation.Point(x, local.Y)));
        if (display < 0) return null;
        var source = Block.Kind == BlockKind.Code ? display : InlineMarkdown.SourceOffset(_runs, display);
        return Math.Clamp(source, 0, Block.Text.Length);
    }

    /// <summary>The caret box at a source offset, in <paramref name="relativeTo"/>'s
    /// coordinates: from the text box while editing, else the displayed text.</summary>
    internal Windows.Foundation.Rect? OffsetRect(int offset, UIElement relativeTo)
    {
        if (!IsRangeEnd) return null;
        if (Block.Kind == BlockKind.Table) return TableOffsetRect(offset, relativeTo);
        offset = Math.Clamp(offset, 0, Block.Text.Length);
        if (_textBox is { } box)
        {
            var length = box.Text.Length;
            var rect = box.GetRectFromCharacterIndex(Math.Min(offset, Math.Max(0, length - 1)), offset >= length && length > 0);
            var origin = box.Control.TransformToVisual(relativeTo).TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
            return new Windows.Foundation.Rect(origin.X, origin.Y, 0, rect.Height);
        }
        if (_display.Parent is null) return null;
        var index = Block.Kind == BlockKind.Code ? offset : DisplayIndex(offset);
        var start = 0;
        foreach (var run in _displayRuns)
        {
            var length = run.Text.Length;
            if (index <= start + length)
            {
                var pointer = run.ContentStart.GetPositionAtOffset(index - start, Microsoft.UI.Xaml.Documents.LogicalDirection.Forward);
                var rect = pointer.GetCharacterRect(Microsoft.UI.Xaml.Documents.LogicalDirection.Forward);
                var origin = _display.TransformToVisual(relativeTo).TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
                return new Windows.Foundation.Rect(origin.X, origin.Y, 0, Math.Max(rect.Height, 1));
            }
            start += length;
        }
        var top = _display.TransformToVisual(relativeTo).TransformPoint(default);
        return new Windows.Foundation.Rect(top.X, top.Y, 0, Math.Max(_display.ActualHeight, 1));
    }

    /// <summary>The moving end of the text box's selection (Shift+arrows extend it).</summary>
    internal int ActiveEnd => _textBox is { } box
        ? box.Control.Document.Selection.Options.HasFlag(Microsoft.UI.Text.SelectionOptions.StartActive) ? box.SelectionStart : box.SelectionStart + box.SelectionLength
        : 0;

    /// <summary>The fixed end of the text box's selection.</summary>
    internal int AnchorEnd => _textBox is { } box
        ? ActiveEnd == box.SelectionStart ? box.SelectionStart + box.SelectionLength : box.SelectionStart
        : 0;

    /// <summary>Whether <paramref name="offset"/> is on the text box's first
    /// (<paramref name="direction"/> &lt; 0) or last line.</summary>
    private bool OnEdgeLine(int offset, int direction)
    {
        var box = _textBox!;
        var length = box.Text.Length;
        if (length == 0) return true;
        var at = box.GetRectFromCharacterIndex(Math.Min(offset, length - 1), offset >= length);
        var edge = direction < 0 ? box.GetRectFromCharacterIndex(0, false) : box.GetRectFromCharacterIndex(length - 1, true);
        return direction < 0 ? at.Top <= edge.Top + 1 : at.Top >= edge.Top - 1;
    }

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
        _textBox.Load(Block.Text);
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
            // Aligned for the old style until measured for the new one.
            Realign();
            _editor.KeepInView(this);
        }
        if (Block.Kind is not (BlockKind.Code or BlockKind.Table))
        {
            _editor.Completion.Update(_textBox);
        }
    }

    /// <summary>RichEdit moves the caret on Home and End but does not always mark
    /// them handled (seen right after editing starts), and the note's scroller
    /// then jumps to its top or bottom. They stay with the block, as on the Mac.</summary>
    private static readonly KeyEventHandler KeepLineKeys = (_, e) =>
    {
        if (e.Key is VirtualKey.Home or VirtualKey.End && !IsDown(VirtualKey.Control)) e.Handled = true;
    };

    /// <summary>A click in the text moves the caret: the run of typing ends.</summary>
    private PointerEventHandler BreakTypingOnPress => _breakTypingOnPress ??= (_, _) => _editor.BreakTyping();

    private PointerEventHandler? _breakTypingOnPress;

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_textBox is null)
        {
            return;
        }
        // Moving the caret ends the run of typing that undoes as one step (as on the Mac).
        if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown)
        {
            _editor.BreakTyping();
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
            // Shift+Up/Down on the first/last line carries the selection into the
            // next block by visual line (NoteEditor.TextRange); otherwise whole blocks.
            case VirtualKey.Up when shift && OnEdgeLine(ActiveEnd, -1) && _editor.ExtendTextFrom(this, -1):
            case VirtualKey.Down when shift && OnEdgeLine(ActiveEnd, 1) && _editor.ExtendTextFrom(this, 1):
                e.Handled = true;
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
            case VirtualKey.V when ctrl && shift && IsDown(VirtualKey.Menu) && Block.Kind != BlockKind.Table:
                // Paste and Match Style (Ctrl+Shift+Alt+V): plain text only; in a
                // code block it is inserted as code, in line blocks as literal lines.
                e.Handled = true;
                _ = _editor.PasteAsync(this, caret, _textBox.SelectionLength, matchStyle: true);
                break;
            case VirtualKey.E when ctrl && !shift && !multiline:
                // Inline code.
                e.Handled = true;
                Wrap("`");
                break;
            case VirtualKey.Enter when !multiline && shift && !ctrl && Block.Kind is BlockKind.Paragraph or BlockKind.Quote or BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task:
                // A line break inside the paragraph, list item or quote (MacMarkdown insertLineBreak).
                e.Handled = true;
                _editor.LineBreak(this, _textBox.SelectionStart, _textBox.SelectionLength);
                break;
            case VirtualKey.Enter when !multiline && !shift:
                e.Handled = true;
                if (!noSelection) DeleteSelection();
                _editor.Split(this, _textBox.SelectionStart);
                break;
            case VirtualKey.Enter when multiline && ctrl:
                // Continue After Code or Table (MacMarkdown exitCode).
                e.Handled = true;
                if (Block.Kind == BlockKind.Code) _editor.ContinueAfter(this);
                else _editor.FocusNext(this);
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
            // The note's first and last text (the Mac's Cmd+Up/Down; Windows' Ctrl+Home/End).
            case VirtualKey.Home when ctrl && !shift:
                e.Handled = true;
                _editor.FocusEdge(end: false);
                break;
            case VirtualKey.End when ctrl && !shift:
                e.Handled = true;
                _editor.FocusEdge(end: true);
                break;
            case VirtualKey.Up when noSelection && OnFirstLine():
                e.Handled = true;
                _editor.MoveLine(this, -1);
                break;
            case VirtualKey.Down when noSelection && OnLastLine():
                e.Handled = true;
                _editor.MoveLine(this, 1);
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
                // Insert or Edit Link… (the Mac's link sheet).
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

    private void DeleteSelection() => _textBox!.DeleteSelection();

    private void InsertText(string text)
    {
        var box = _textBox!;
        var start = box.SelectionStart;
        box.Text = box.Text.Remove(start, box.SelectionLength).Insert(start, text);
        box.Select(start + text.Length, 0);
        box.NotifyChanged();
    }

    private void Wrap(string marker, string? closing = null)
    {
        closing ??= marker;
        var box = _textBox!;
        var start = box.SelectionStart;
        var selected = box.SelectedText;
        if (selected.Length == 0 && box.Rich)
        {
            // Nothing selected: what is typed next takes the formatting (the Mac's typing attributes).
            box.HoldWrap(marker, closing);
            return;
        }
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

    /// <summary>Ctrl+K: the Insert/Edit link sheet for the link at the caret
    /// or the selection (NoteEditor.EditLinkAsync).</summary>
    private void InsertLink()
    {
        if (_textBox is not { } box) return;
        _ = _editor.EditLinkAsync(this, box.SelectionStart, box.SelectionLength);
    }

    /// <summary>The link menu (MacMarkdown menu(for:)): Edit link…, Remove
    /// link and Copy link for the link at <paramref name="sourceOffset"/>.</summary>
    private MenuFlyout? LinkMenu(int sourceOffset, Windows.Foundation.Point at = default)
    {
        if (InlineLinks.At(Block.Text, sourceOffset, 0) is null) return null;
        var menu = new MenuFlyout();
        // Preview linked note (MacMarkdown previewMenuLink): every link but a web address.
        if (LinkAt(DisplayIndex(sourceOffset)) is { } link
            && !(Uri.TryCreate(link.Target, UriKind.Absolute, out var web) && (web.Scheme == Uri.UriSchemeHttp || web.Scheme == Uri.UriSchemeHttps)))
        {
            var preview = new MenuFlyoutItem { Text = "Preview Linked Note" };
            preview.Click += (_, _) =>
            {
                if (!_editor.Preview.ShowNow(_display, at, link.Target, link.IsWiki)) ReportProblem("The linked note couldn’t be found, so there is nothing to preview.");
            };
            menu.Items.Add(preview);
        }
        if (Block.IsEditable && _editor.Session is not null && !_editor.ReadOnly)
        {
            var edit = new MenuFlyoutItem { Text = "Edit Link…" };
            edit.Click += async (_, _) => await _editor.EditLinkAsync(this, sourceOffset, 0);
            menu.Items.Add(edit);
            var remove = new MenuFlyoutItem { Text = "Remove Link" };
            remove.Click += (_, _) => _editor.RemoveLink(this, sourceOffset);
            menu.Items.Add(remove);
        }
        var copy = new MenuFlyoutItem { Text = "Copy Link" };
        copy.Click += (_, _) => _editor.CopyLink(this, sourceOffset);
        menu.Items.Add(copy);
        return menu;
    }

    /// <summary>Test hook: the link menu for the displayed link at a source offset.</summary>
    internal void ShowLinkMenuForTest(int sourceOffset)
    {
        EndEdit();
        LinkMenu(sourceOffset)?.ShowAt(_display);
    }

    // Test hooks: an image's double-click and Expand Image actions (the last one shown).
    private Func<Task>? _imageDoubleClick;
    private Action? _imageExpand;

    internal Task DoubleClickImageForTest() => _imageDoubleClick?.Invoke() ?? Task.CompletedTask;

    internal void ExpandImageForTest() => _imageExpand?.Invoke();

    /// <summary>Test hook: the first image preview's context menu.</summary>
    internal void ShowImageMenuForTest()
    {
        static Border? Host(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Border { ContextFlyout: MenuFlyout } border) return border;
                if (Host(child) is { } found) return found;
            }
            return null;
        }
        if (Host(_content) is { } host) host.ContextFlyout.ShowAt(host);
    }

    /// <summary>Adds the link commands to the text menu while the caret is in a link.</summary>
    private void AddLinkCommands(EditBox box)
    {
        if (box.Control.ContextFlyout is not TextCommandBarFlyout commands) return;
        commands.Opening += (_, _) =>
        {
            for (var index = commands.SecondaryCommands.Count - 1; index >= 0; index--)
            {
                if (commands.SecondaryCommands[index] is FrameworkElement { Tag: "zerus-link" }) commands.SecondaryCommands.RemoveAt(index);
            }
            if (_textBox != box || Block.Kind is BlockKind.Code or BlockKind.Table) return;
            var start = box.SelectionStart;
            var length = box.SelectionLength;
            var inLink = InlineLinks.At(Block.Text, start, length) is not null;
            var items = new List<AppBarButton>();
            var edit = new AppBarButton { Label = inLink ? "Edit Link…" : "Insert Link…", Tag = "zerus-link" };
            edit.Click += async (_, _) => await _editor.EditLinkAsync(this, start, length);
            items.Add(edit);
            if (inLink)
            {
                var remove = new AppBarButton { Label = "Remove Link", Tag = "zerus-link" };
                remove.Click += (_, _) => _editor.RemoveLink(this, start);
                items.Add(remove);
                var copy = new AppBarButton { Label = "Copy Link", Tag = "zerus-link" };
                copy.Click += (_, _) => _editor.CopyLink(this, start);
                items.Add(copy);
            }
            var separator = new AppBarSeparator { Tag = "zerus-link" };
            commands.SecondaryCommands.Insert(0, separator);
            for (var index = items.Count - 1; index >= 0; index--) commands.SecondaryCommands.Insert(0, items[index]);
        };
    }

    internal static Brush Brush(string key) =>
        EditorStyle.Override(key)
            ?? (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Gray));
}
