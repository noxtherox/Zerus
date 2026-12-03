using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Zerus.App.Links;

/// <summary>
/// Document thumbnails (macOS: the pane header's file icon and, for Office
/// and other files without a built-in preview, a Quick Look thumbnail card
/// with Open externally). Windows' shell thumbnails come from the file's own
/// thumbnail handler; nothing is cached on disk.
/// </summary>
internal sealed partial class FileHubCard
{
    /// <summary>The file's shell icon (36×36), with a glyph until it loads or when unavailable.</summary>
    private static Grid HeaderIcon(string? path, string name)
    {
        var host = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Top };
        var glyph = new FontIcon { Glyph = Glyph(name), FontSize = 28, Opacity = 0.75 };
        host.Children.Add(glyph);
        if (path is not null)
        {
            var image = new Image { Width = 36, Height = 36, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, "File icon");
            host.Children.Add(image);
            _ = LoadAsync(image, path, ThumbnailMode.ListView, 36, _ => glyph.Visibility = Visibility.Collapsed);
        }
        return host;
    }

    /// <summary>A thumbnail card for a document Zerus can't preview, shown
    /// only when Windows has a real thumbnail (not just an icon) for it.</summary>
    private StackPanel ThumbnailCard(string path)
    {
        var card = new StackPanel { Spacing = 8, Padding = new Thickness(14, 4, 14, 10), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
        var image = new Image { MaxWidth = 320, MaxHeight = 360, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, "Document thumbnail");
        card.Children.Add(new Border { Child = image, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush"), HorizontalAlignment = HorizontalAlignment.Left });
        card.Children.Add(LinkUi.Button("Open externally", () => LinkUi.Fire(OpenAsync(path))));
        _ = LoadAsync(image, path, ThumbnailMode.SingleItem, 320, thumbnail =>
        {
            if (thumbnail.Type == ThumbnailType.Image) card.Visibility = Visibility.Visible;
        });
        return card;
    }

    private static async Task LoadAsync(Image image, string path, ThumbnailMode mode, uint size, Action<StorageItemThumbnail> loaded)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(mode, size, ThumbnailOptions.UseCurrentScale);
            if (thumbnail is null || thumbnail.Size == 0) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumbnail);
            image.Source = bitmap;
            loaded(thumbnail);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // No thumbnail: the glyph (or nothing) stays.
        }
    }
}
