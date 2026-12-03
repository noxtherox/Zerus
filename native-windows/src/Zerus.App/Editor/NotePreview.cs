using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Hover previews of linked notes (MacNotePreview): resting the pointer on a
/// note link for 450 ms shows the linked note's title, path and beginning (or
/// the linked heading's section) without opening, saving or fetching anything.
/// The card doesn't take focus and closes when the pointer moves away.
/// </summary>
internal sealed class NotePreview
{
    private readonly NoteEditor _editor;
    private readonly DispatcherQueueTimer _timer;
    private (FrameworkElement Anchor, Windows.Foundation.Point At, string Target, bool IsWiki)? _pending;
    private string? _shownTarget;
    private Flyout? _flyout;

    public NotePreview(NoteEditor editor)
    {
        _editor = editor;
        _timer = editor.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(450);
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Show();
    }

    /// <summary>The pointer is over a link (or over nothing, when <paramref name="target"/> is null).</summary>
    public void Hover(FrameworkElement anchor, Windows.Foundation.Point at, string? target, bool isWiki)
    {
        if (target is null)
        {
            _pending = null;
            _timer.Stop();
            return;
        }
        if (_shownTarget == target && _flyout?.IsOpen == true) return;
        if (_pending is { } pending && pending.Target == target) return;
        _pending = (anchor, at, target, isWiki);
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Shows the preview at once (the link menu's Preview Linked Note).
    /// False when the link doesn't resolve to a note.</summary>
    public bool ShowNow(FrameworkElement anchor, Windows.Foundation.Point at, string target, bool isWiki)
    {
        _timer.Stop();
        if (Resolve(target, isWiki) is null) return false;
        _pending = (anchor, at, target, isWiki);
        // Asked for from the menu: stays until dismissed.
        Show(sticky: true);
        return true;
    }

    public void Hide()
    {
        _timer.Stop();
        _pending = null;
        _shownTarget = null;
        _flyout?.Hide();
        _flyout = null;
    }

    /// <summary>The note and heading a link points to, when it is a single
    /// note: web addresses and missing notes have no preview.</summary>
    private (string Title, string Path, string Content, string? Heading)? Resolve(string target, bool isWiki)
    {
        if (!isWiki && Uri.TryCreate(target, UriKind.Absolute, out var url) && url.Scheme.Length > 1) return null;
        var (note, heading) = HeadingLinks.Split(target);
        if (!isWiki)
        {
            try
            {
                note = Uri.UnescapeDataString(note);
            }
            catch (UriFormatException)
            {
                return null;
            }
        }
        if (note.Length == 0)
        {
            if (_editor.Session is not { } session || heading is null) return null;
            var content = session.Document.Serialize();
            return (NoteOperations.AppleTitle(session.RelativePath, content), session.RelativePath, content, heading);
        }
        return _editor.ResolveNote?.Invoke(note) is { } found ? (found.Title, found.Path, found.Content, heading) : null;
    }

    private void Show(bool sticky = false)
    {
        if (_pending is not { } pending || pending.Anchor.XamlRoot is null) return;
        _pending = null;
        if (Resolve(pending.Target, pending.IsWiki) is not { } note) return;
        _flyout?.Hide();
        var panel = new StackPanel { Spacing = 6, Width = 340 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = note.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        var close = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(6), Background = null, BorderThickness = new Thickness(0) };
        ToolTipService.SetToolTip(close, "Close preview");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close preview");
        close.Click += (_, _) => Hide();
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock { Text = note.Path, FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });
        if (note.Heading is { } heading && HeadingLinks.Target(heading, HeadingLinks.Entries(BlockDocument.Parse(note.Content))) is null)
        {
            panel.Children.Add(new TextBlock { Text = "⚠ Heading no longer exists", FontSize = 12 });
        }
        panel.Children.Add(new Border { Height = 1, Background = BlockRow.Brush("DividerStrokeColorDefaultBrush") });
        var excerpt = HeadingLinks.Excerpt(note.Content, note.Title, note.Heading);
        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 190,
            Content = new TextBlock
            {
                Text = string.Join("\n", BlockDocument.Parse(excerpt).Blocks.Select(Plain)).Trim(),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                FontSize = 13,
            },
        });
        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new TextBlock { Text = "Note preview", FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
        var open = new Button { Content = "Open note" };
        var (target, isWiki) = (pending.Target, pending.IsWiki);
        open.Click += (_, _) =>
        {
            Hide();
            _editor.FollowLink(target, isWiki);
        };
        Grid.SetColumn(open, 1);
        footer.Children.Add(open);
        panel.Children.Add(footer);
        var flyout = new Flyout { Content = panel, ShouldConstrainToRootBounds = true };
        flyout.Closed += (_, _) =>
        {
            if (_flyout == flyout)
            {
                _flyout = null;
                _shownTarget = null;
            }
        };
        _flyout = flyout;
        _shownTarget = target;
        flyout.ShowAt(pending.Anchor, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(pending.At.X, pending.At.Y + 14),
            ShowMode = sticky ? FlyoutShowMode.Standard : FlyoutShowMode.TransientWithDismissOnPointerMoveAway,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        });
    }

    /// <summary>A block as plain text: markers removed, inline formatting shown as text.</summary>
    private static string Plain(Block block) => block.Kind switch
    {
        BlockKind.Blank or BlockKind.Rule => string.Empty,
        BlockKind.Code or BlockKind.Table => block.Text,
        BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task => "• " + Inline(block.Text),
        _ => Inline(block.Text),
    };

    private static string Inline(string text) => string.Concat(InlineMarkdown.Parse(text).Select(run => run.Text));
}
