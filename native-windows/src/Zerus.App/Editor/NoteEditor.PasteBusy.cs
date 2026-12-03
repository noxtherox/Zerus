using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Zerus.App.Editor;

/// <summary>
/// A slow paste (MacRichEditor onPasteBusy / cancelPaste): while the clipboard
/// is read and converted (HTML with images to download, a large fragment),
/// the editor is locked, a "Preparing clipboard… Esc to cancel" overlay shows
/// at the top right once it takes noticeably long, and Esc cancels the paste
/// without changing the note.
/// </summary>
public sealed partial class NoteEditor
{
    // Shown only when a paste takes longer than this, so quick pastes don't flash.
    private static readonly TimeSpan PasteBusyDelay = TimeSpan.FromMilliseconds(250);

    private readonly Grid _pasteLock = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed };
    // The paste being prepared (disposed when it ends).
    private sealed record PendingPaste(CancellationTokenSource Cancel);

    private PendingPaste? _pasteCancel;

    /// <summary>Whether a paste is being prepared (the editor ignores input).</summary>
    internal bool Pasting => _pasteCancel is not null;

    private void InitializePasteBusy(Grid root)
    {
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 52, 16, 16),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = BlockRow.Brush("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = BlockRow.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new ProgressRing { IsActive = true, Width = 14, Height = 14 });
        content.Children.Add(new TextBlock { Text = "Preparing clipboard… Esc to cancel", FontSize = 12, Foreground = BlockRow.Brush("TextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        badge.Child = content;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, "Preparing clipboard… Esc to cancel");
        _pasteLock.Children.Add(badge);
        Grid.SetRow(_pasteLock, 0);
        Grid.SetRowSpan(_pasteLock, 4);
        root.Children.Add(_pasteLock);
    }

    /// <summary>Starts a paste: locks the editor (after a moment, visibly) and
    /// returns the token Esc cancels; null when a paste is already running.</summary>
    private CancellationToken? BeginPaste()
    {
        if (_pasteCancel is not null) return null;
        var pending = _pasteCancel = new PendingPaste(new CancellationTokenSource());
        // Keys go to the editor itself (Esc cancels; typing is ignored) and the overlay takes the pointer.
        _pasteLock.Visibility = Visibility.Visible;
        _pasteLock.Opacity = 0;
        Focus(FocusState.Programmatic);
        var later = DispatcherQueue.CreateTimer();
        later.Interval = PasteBusyDelay;
        later.IsRepeating = false;
        later.Tick += (_, _) =>
        {
            if (ReferenceEquals(pending, _pasteCancel)) _pasteLock.Opacity = 1;
        };
        later.Start();
        return pending.Cancel.Token;
    }

    private void EndPaste()
    {
        _pasteCancel?.Cancel.Dispose();
        _pasteCancel = null;
        _pasteLock.Visibility = Visibility.Collapsed;
    }

    /// <summary>Esc while preparing a paste.</summary>
    private void CancelPaste() => _pasteCancel?.Cancel.Cancel();
}
