using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Image preview tools: drag resize (the Mac's selected-image handle: drag
/// the bottom-right corner, keeping the aspect ratio, up to the editor width,
/// 1000 points high and 8192 wide; the new width is written as
/// <c>&lt;img width&gt;</c> like NativeImageMarkup, the height only when one
/// was set) and Retry for a remote image that could not be loaded.
/// </summary>
internal sealed partial class BlockRow
{
    private void AttachResize(Border host, Image picture, NoteImage image, ImageMarkup? markup, int start)
    {
        if (markup is null || !Block.IsEditable || start < 0) return;
        var frame = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        host.Child = null;
        frame.Children.Add(picture);
        var handle = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brush("AccentFillColorDefaultBrush"),
            Background = Brush("SolidBackgroundFillColorBaseBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -6, -6),
            Opacity = 0,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(handle, "Resize image");
        ToolTipService.SetToolTip(handle, "Drag to resize");
        var label = new Border
        {
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(4),
            Background = Brush("SolidBackgroundFillColorBaseBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock { FontSize = 12 },
        };
        frame.Children.Add(label);
        frame.Children.Add(handle);
        host.Child = frame;

        var text = Block.Text;
        var dragging = false;
        var ratio = image.PixelHeight / (double)Math.Max(1, image.PixelWidth);
        double startX = 0, original = 0, preview = 0;
        // The row owns the cursor (ProtectedCursor is per element subclass).
        handle.PointerEntered += (_, _) => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthwestSoutheast);
        handle.PointerExited += (_, _) => { if (!dragging) ProtectedCursor = null; };
        host.PointerEntered += (_, _) => handle.Opacity = 1;
        host.PointerExited += (_, _) => { if (!dragging) handle.Opacity = 0; };
        handle.PointerPressed += (_, e) =>
        {
            if (_editor.ReadOnly) return;
            e.Handled = true;
            dragging = handle.CapturePointer(e.Pointer);
            startX = e.GetCurrentPoint(this).Position.X;
            original = preview = picture.ActualWidth;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            e.Handled = true;
            var available = Math.Max(16, ActualWidth - 48);
            preview = Math.Min(Math.Min(8192 * EditorStyle.Scale, available), Math.Min(1000 * EditorStyle.Scale / Math.Max(0.001, ratio), Math.Max(16, original + e.GetCurrentPoint(this).Position.X - startX)));
            picture.Width = preview;
            picture.MaxWidth = preview;
            picture.MaxHeight = Math.Max(1, preview * ratio);
            ((TextBlock)label.Child).Text = $"{Math.Round(preview / EditorStyle.Scale)} × {Math.Round(preview * ratio / EditorStyle.Scale)}";
            label.Visibility = Visibility.Visible;
        };
        void Finish(bool apply)
        {
            if (!dragging) return;
            dragging = false;
            label.Visibility = Visibility.Collapsed;
            handle.Opacity = 0;
            ProtectedCursor = null;
            if (apply && Math.Abs(preview - original) >= 1)
            {
                _editor.ResizeImage(this, start, text, preview / EditorStyle.Scale, preview * ratio / EditorStyle.Scale);
            }
            else
            {
                picture.ClearValue(WidthProperty);
                picture.MaxWidth = original;
            }
        }
        handle.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            handle.ReleasePointerCapture(e.Pointer);
            Finish(apply: true);
        };
        handle.PointerCaptureLost += (_, _) => Finish(apply: false);
    }

    /// <summary>A remote image that failed offers Retry (the Mac's image menu).</summary>
    private void AddRemoteRetry(Border host, string reference, string caption, NoteSession session, ImageMarkup? markup, int start)
    {
        if (!RemoteImages.IsRemote(reference) || host.Child is not FrameworkElement unavailable) return;
        var retry = new Button { Content = "Retry", VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(retry, "Retry remote image");
        retry.Click += async (_, _) =>
        {
            RemoteImages.Forget(reference);
            host.Child = null;
            await LoadImageAsync(host, reference, caption, session, markup, start);
        };
        host.Child = null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(unavailable);
        row.Children.Add(retry);
        host.Child = row;
    }
}
