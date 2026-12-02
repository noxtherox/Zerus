using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Zerus.App.Links;

/// <summary>
/// Renders a document for the Files hub and preview windows
/// (<c>MacDocumentSurface</c>): PDFs in the reader, HTML through the safe
/// preview, images, plain text; Office and other files get a card that
/// opens them in their default app.
/// </summary>
internal sealed partial class DocumentPreview : UserControl
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".svg" };
    private static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".log", ".ini", ".toml", ".css", ".js", ".ts", ".py", ".cs", ".swift", ".rs", ".sh", ".ps1" };
    private const long TextLimit = 2 * 1024 * 1024;

    public DocumentPreview(string path, string identity)
    {
        var extension = Path.GetExtension(path);
        Content = extension.ToLowerInvariant() switch
        {
            ".pdf" => new PdfView(path),
            ".html" or ".htm" => new HtmlPreview(path, identity),
            _ when Images.Contains(extension) => Image(path),
            _ when Texts.Contains(extension) => Text(path),
            _ => Card(path),
        };
    }

    /// <summary>PDF, HTML and images always preview; text files too (MacDocumentPreviewability).</summary>
    public static bool CanPreview(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase) || Images.Contains(extension) || Texts.Contains(extension);
    }

    private static ScrollViewer Image(string path)
    {
        var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.None, HorizontalAlignment = HorizontalAlignment.Center };
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            image.Source = new SvgImageSource(new Uri(path));
        }
        else
        {
            // Natural size (never upscaled); the scroll viewer zooms.
            image.Source = new BitmapImage(new Uri(path));
        }
        return new ScrollViewer
        {
            Content = image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Enabled,
            Padding = new Thickness(12),
        };
    }

    private static ScrollViewer Text(string path)
    {
        var block = new TextBlock
        {
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(16),
        };
        try
        {
            var info = new FileInfo(path);
            using var stream = File.OpenRead(path);
            var buffer = new byte[Math.Min(info.Length, TextLimit)];
            stream.ReadExactly(buffer);
            block.Text = new System.Text.UTF8Encoding(false, false).GetString(buffer) + (info.Length > TextLimit ? "\n\n… (preview shows the first 2 MB)" : string.Empty);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            block.Text = "The file couldn't be read: " + error.Message;
        }
        return new ScrollViewer { Content = block };
    }

    private static StackPanel Card(string path)
    {
        var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(20) };
        panel.Children.Add(new FontIcon { Glyph = "", FontSize = 56, Opacity = 0.7 });
        panel.Children.Add(new TextBlock { Text = Path.GetFileName(path), Style = LinkUi.Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        panel.Children.Add(LinkUi.Caption("This file opens in its own app."));
        var open = LinkUi.Button("Open externally", () => LinkUi.Fire(LinkUi.OpenWithDefaultAppAsync(path)));
        open.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(open);
        return panel;
    }
}

/// <summary>
/// A document in its own window (<c>MacLeasedPreview</c>): the PDF reader or
/// HTML preview for attachments and file notes, with Open externally and
/// Show in File Explorer.
/// </summary>
internal sealed partial class PreviewWindow : Window
{
    public PreviewWindow(string path, string identity)
    {
        Title = Path.GetFileName(path) + " – Zerus";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(960 * scale), (int)(820 * scale)));
        var bar = new Grid { Padding = new Thickness(14, 10, 14, 10), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new TextBlock { Text = Path.GetFileName(path), Style = LinkUi.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var open = LinkUi.Button("Open externally", () => LinkUi.Fire(LinkUi.OpenWithDefaultAppAsync(path)));
        Grid.SetColumn(open, 1);
        bar.Children.Add(open);
        var reveal = LinkUi.Button("Show in File Explorer", () => LinkUi.ShowInExplorer(path));
        Grid.SetColumn(reveal, 2);
        bar.Children.Add(reveal);
        var layout = new Grid { Background = LinkUi.Brush("SolidBackgroundFillColorBaseBrush") };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(bar);
        var preview = new DocumentPreview(path, identity);
        Grid.SetRow(preview, 1);
        layout.Children.Add(preview);
        layout.RequestedTheme = Models.AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        Content = layout;
        InterfaceScale.Track(this);
        // Closing the window ends its HTML preview's downloads: ask first.
        var confirmed = false;
        AppWindow.Closing += async (_, args) =>
        {
            if (confirmed || !HtmlDownloads.Blocks(AppWindow.Id, quitting: false)) return;
            args.Cancel = true;
            if (!await HtmlDownloads.ConfirmCloseAsync(layout.XamlRoot, AppWindow.Id, quitting: false)) return;
            confirmed = true;
            Close();
        };
    }

    /// <summary>Opens a preview window (shown without activation under UI automation).</summary>
    public static PreviewWindow Show(string path, string identity)
    {
        var window = new PreviewWindow(path, identity);
        if (App.Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
        return window;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
