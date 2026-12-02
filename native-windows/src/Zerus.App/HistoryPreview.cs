using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Zerus.Core;
using Zerus.Core.Editing;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Read-only note rendering for Version History (MacRecoveryText): the body
/// as formatted Markdown with its images, or the whole file as Markdown
/// source with its properties. Images come only from the caller's loader, so
/// a saved version shows its frozen snapshots, never today's files.
/// </summary>
internal static class HistoryPreview
{
    private const long MaxBytes = 50L * 1024 * 1024;

    /// <summary>Image bytes for a reference, or null when unavailable.</summary>
    internal delegate byte[]? ImageSource(string reference);

    /// <param name="elsewhere">References of saved images on another page
    /// (MacHistoryPreview paging): shown as a placeholder, not loaded.</param>
    public static FrameworkElement Build(string content, bool source, ImageSource images, Func<string, bool>? elsewhere = null)
    {
        var panel = new StackPanel { Spacing = 6, Padding = new Thickness(4) };
        var document = BlockDocument.Parse(content);
        if (source)
        {
            panel.Children.Add(new TextBlock
            {
                Text = content,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 13,
            });
            return panel;
        }
        foreach (var block in document.Blocks)
        {
            switch (block.Kind)
            {
                case BlockKind.Blank:
                    continue;
                case BlockKind.Rule:
                    panel.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = Brush("DividerStrokeColorDefaultBrush") });
                    continue;
                case BlockKind.Code:
                case BlockKind.Table:
                    panel.Children.Add(new Border
                    {
                        Padding = new Thickness(10, 8, 10, 8),
                        CornerRadius = new CornerRadius(6),
                        Background = Brush("SubtleFillColorSecondaryBrush"),
                        Child = new TextBlock { Text = block.Text, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 },
                    });
                    continue;
            }
            var runs = InlineMarkdown.Parse(block.Text);
            if (runs.Any(run => !run.Style.HasFlag(InlineStyle.Image) && run.Text.Trim().Length > 0))
            {
                panel.Children.Add(Text(block, runs));
            }
            foreach (var (_, _, image) in ImageMarkup.Find(block.Text))
            {
                panel.Children.Add(Picture(image, images, elsewhere));
            }
        }
        if (panel.Children.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "This version has no text.", Opacity = 0.7 });
        }
        return panel;
    }

    private static RichTextBlock Text(Zerus.Core.Editing.Block block, List<InlineRun> runs)
    {
        var text = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 14 };
        var paragraph = new Paragraph();
        var prefix = block.Kind switch
        {
            BlockKind.Bullet => "•  ",
            BlockKind.Ordered => block.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".  ",
            BlockKind.Task => block.IsChecked ? "☑  " : "☐  ",
            _ => string.Empty,
        };
        if (prefix.Length > 0) paragraph.Inlines.Add(new Run { Text = prefix });
        foreach (var run in runs)
        {
            if (run.Style.HasFlag(InlineStyle.Image)) continue;
            var inline = new Run { Text = run.Text };
            if (run.Style.HasFlag(InlineStyle.Bold)) inline.FontWeight = FontWeights.SemiBold;
            if (run.Style.HasFlag(InlineStyle.Italic)) inline.FontStyle = Windows.UI.Text.FontStyle.Italic;
            if (run.Style.HasFlag(InlineStyle.Code)) inline.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            var decorations = Windows.UI.Text.TextDecorations.None;
            if (run.Style.HasFlag(InlineStyle.Strike)) decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
            if (run.Style.HasFlag(InlineStyle.Underline)) decorations |= Windows.UI.Text.TextDecorations.Underline;
            inline.TextDecorations = decorations;
            if (run.Style.HasFlag(InlineStyle.Link) || run.Style.HasFlag(InlineStyle.WikiLink))
            {
                // Only web and mail links open from a saved version (MacRecoveryView previewLink).
                if (run.Target is { } target && Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    var link = new Hyperlink { NavigateUri = uri };
                    link.Inlines.Add(inline);
                    paragraph.Inlines.Add(link);
                    continue;
                }
                inline.Foreground = Brush("AccentTextFillColorPrimaryBrush");
            }
            paragraph.Inlines.Add(inline);
        }
        text.Blocks.Add(paragraph);
        var level = block.HeadingLevel;
        if (level > 0)
        {
            text.FontSize = level switch { 1 => 26, 2 => 21, 3 => 18, _ => 16 };
            text.FontWeight = FontWeights.SemiBold;
            text.Margin = new Thickness(0, 6, 0, 2);
        }
        var indent = block.IsListItem ? 4 + block.Indent * 6 : 0;
        if (block.Kind == BlockKind.Quote || block.Quote.Length > 0)
        {
            return Quote(text, indent);
        }
        text.Margin = new Thickness(indent, text.Margin.Top, 0, text.Margin.Bottom);
        return text;
    }

    private static RichTextBlock Quote(RichTextBlock text, int indent)
    {
        text.Margin = new Thickness(indent + 12, 0, 0, 0);
        text.Foreground = Brush("TextFillColorSecondaryBrush");
        return text;
    }

    private static Border Picture(ImageMarkup image, ImageSource images, Func<string, bool>? elsewhere)
    {
        var caption = image.Caption.Length > 0 ? image.Caption : image.Reference;
        var host = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6) };
        if (elsewhere?.Invoke(image.Reference) == true)
        {
            host.Padding = new Thickness(12, 8, 12, 8);
            host.Background = Brush("SubtleFillColorSecondaryBrush");
            host.Child = new TextBlock { Text = $"Saved image on another page: {caption}", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorTertiaryBrush") };
            return host;
        }
        byte[]? bytes = null;
        try
        {
            bytes = images(image.Reference);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or HistoryException)
        {
            bytes = null;
        }
        if (bytes is null || bytes.Length > MaxBytes)
        {
            host.Padding = new Thickness(12, 8, 12, 8);
            host.Background = Brush("SubtleFillColorSecondaryBrush");
            var message = image.Reference.StartsWith("zerus-history-unavailable:", StringComparison.Ordinal)
                ? $"Image not saved with this version: {caption}"
                : $"Image unavailable: {caption}";
            host.Child = new TextBlock { Text = message, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextFillColorTertiaryBrush") };
            return host;
        }
        var picture = new Image { Stretch = Stretch.Uniform, MaxHeight = 480 };
        if (image.Width is { } width) picture.MaxWidth = width;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picture, "Saved image: " + caption);
        host.Child = picture;
        _ = LoadAsync(picture, bytes, image.Width is null);
        return host;
    }

    private static async Task LoadAsync(Image picture, byte[] bytes, bool natural)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            var scale = picture.XamlRoot?.RasterizationScale ?? 1;
            if (natural) picture.MaxWidth = Math.Max(16, bitmap.PixelWidth / scale);
            picture.Source = bitmap;
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException)
        {
            if (picture.Parent is Border host)
            {
                host.Child = new TextBlock { Text = "This saved image can't be shown.", FontSize = 13, Foreground = Brush("TextFillColorTertiaryBrush") };
            }
        }
    }

    /// <summary>Reads a vault file a note refers to (relative to the note or
    /// the vault), at most 50 MB.</summary>
    public static byte[]? VaultImage(string root, string notePath, string reference)
    {
        if (reference.Length == 0 || reference.Contains(':', StringComparison.Ordinal) && Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme.Length > 1)
        {
            return null;
        }
        foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
        {
            var info = new FileInfo(candidate);
            if (info.Exists && info.Length <= MaxBytes) return File.ReadAllBytes(candidate);
        }
        return null;
    }

    private static Brush Brush(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);
}
