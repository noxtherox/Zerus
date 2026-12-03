using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Insert image / Edit image (MacImageInsertView, MacImageEditView):
/// an image address or a local file (PNG, JPEG, GIF, WebP, BMP or SVG, shown
/// as a preview), description, title and an optional size. A chosen file is
/// copied into <c>assets/</c> (an external note's project folder) only when
/// Insert or Save is pressed, so Cancel leaves nothing behind. External notes
/// without a project folder offer "Choose project folder…". Leaving the size
/// blank keeps automatic sizing; the original file is never changed.</summary>
internal static class ImageDialog
{
    private static readonly string[] FileTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"];

    private sealed record PendingFile(string Name, byte[] Bytes);

    public static async Task<ImageMarkup?> ShowAsync(FrameworkElement owner, ImageMarkup? current, NoteSession session, Func<Task>? chooseProject = null)
    {
        if (owner.XamlRoot is null) return null;
        var inserting = current is null;
        var address = new TextBox { Header = "Image address", Text = current?.Reference ?? string.Empty, PlaceholderText = "https://… or assets/picture.png" };
        var caption = new TextBox { Header = "Description", Text = current?.Caption ?? string.Empty };
        var title = new TextBox { Header = "Title", Text = current?.Title ?? string.Empty };
        var width = new TextBox { Header = "Width (px)", Text = current?.Width?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Width = 120 };
        var height = new TextBox { Header = "Height (px)", Text = current?.Height?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Width = 120 };
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        void Problem(string? message)
        {
            issue.Text = message ?? string.Empty;
            issue.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        }

        // Image source: an address, or a local file copied on Insert.
        PendingFile? pending = null;
        var source = new RadioButtons { Header = "Image source", MaxColumns = 2, Visibility = inserting ? Visibility.Visible : Visibility.Collapsed };
        source.Items.Add("Image address");
        source.Items.Add("Local file");
        source.SelectedIndex = 0;
        var choose = new Button { Content = inserting ? "Choose image…" : "Choose file…", VerticalAlignment = VerticalAlignment.Bottom };
        var fileName = new TextBlock { Text = "No image selected", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
        var preview = new Image { Height = 120, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Image preview");
        var fileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileRow.Children.Add(choose);
        fileRow.Children.Add(fileName);
        var filePanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        filePanel.Children.Add(fileRow);
        filePanel.Children.Add(preview);
        if (chooseProject is not null && session.IsExternal)
        {
            var project = new Button { Content = session.Project is null ? "Choose project folder…" : "Change project folder…" };
            ToolTipService.SetToolTip(project, "Images are copied into the project folder’s assets/ folder.");
            project.Click += async (_, _) =>
            {
                project.IsEnabled = false;
                try
                {
                    await chooseProject();
                    project.Content = session.Project is null ? "Choose project folder…" : "Change project folder…";
                }
                finally
                {
                    project.IsEnabled = true;
                }
            };
            filePanel.Children.Add(project);
        }
        var addressRow = new Grid { ColumnSpacing = 8 };
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addressRow.Children.Add(address);
        if (!inserting)
        {
            // Editing: replace the image with a file, copied on Save.
            fileRow.Children.Remove(choose);
            Grid.SetColumn(choose, 1);
            addressRow.Children.Add(choose);
        }
        bool FromFile() => inserting ? source.SelectedIndex == 1 : pending is not null;
        source.SelectionChanged += (_, _) =>
        {
            addressRow.Visibility = FromFile() ? Visibility.Collapsed : Visibility.Visible;
            filePanel.Visibility = FromFile() ? Visibility.Visible : Visibility.Collapsed;
            Problem(null);
        };
        choose.Click += async (_, _) =>
        {
            try
            {
                // Scripted under UI automation (ZERUS_TEST_PICK_FILE).
                var picked = await Zerus.App.Links.LinkUi.PickFileAsync(owner.XamlRoot.ContentIslandEnvironment.AppWindowId, FileTypes);
                if (picked is null) return;
                choose.IsEnabled = false;
                var bytes = await Task.Run(() => new FileInfo(picked).Length > SvgImage.MaxBytes ? null : File.ReadAllBytes(picked));
                if (bytes is null)
                {
                    Problem("Choose a supported image up to 50 MB.");
                    return;
                }
                // Decoded only for the preview and the size limits (MacImagePixels.decode).
                var decoded = await NoteImages.DecodeAsync(bytes);
                if (decoded is null || decoded.PixelWidth <= 0 || decoded.PixelHeight <= 0)
                {
                    Problem("This image could not be decoded.");
                    return;
                }
                if (decoded.PixelWidth > 16_384 || decoded.PixelHeight > 16_384 || (long)decoded.PixelWidth * decoded.PixelHeight > 40_000_000)
                {
                    Problem("Choose a supported image up to 50 MB, 40 megapixels and 16,384 pixels per side.");
                    return;
                }
                pending = new PendingFile(NoteOperations.ImportName(Path.GetFileName(picked)), bytes);
                fileName.Text = pending.Name;
                preview.Source = decoded.Bitmap;
                preview.Visibility = Visibility.Visible;
                if (!inserting)
                {
                    address.Text = pending.Name;
                    address.IsEnabled = false;
                    filePanel.Visibility = Visibility.Visible;
                    fileRow.Visibility = Visibility.Collapsed;
                }
                if (caption.Text.Length == 0) caption.Text = Path.GetFileNameWithoutExtension(picked);
                Problem(null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                Problem(error.Message);
            }
            finally
            {
                choose.IsEnabled = true;
            }
        };

        // Keep aspect ratio (MacImageEditView keepRatio): on unless a height
        // was set; the height is then disabled and saved as automatic.
        var keepRatio = new CheckBox { Content = "Keep aspect ratio", IsChecked = current?.Height is null };
        height.IsEnabled = keepRatio.IsChecked != true;
        keepRatio.Checked += (_, _) => height.IsEnabled = false;
        keepRatio.Unchecked += (_, _) => height.IsEnabled = true;
        var automatic = new Button { Content = "Automatic size", VerticalAlignment = VerticalAlignment.Bottom };
        automatic.Click += (_, _) =>
        {
            width.Text = string.Empty;
            height.Text = string.Empty;
            keepRatio.IsChecked = true;
        };
        var size = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        size.Children.Add(width);
        size.Children.Add(height);
        size.Children.Add(automatic);
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(source);
        panel.Children.Add(addressRow);
        panel.Children.Add(filePanel);
        panel.Children.Add(caption);
        panel.Children.Add(title);
        panel.Children.Add(size);
        panel.Children.Add(keepRatio);
        panel.Children.Add(new TextBlock
        {
            Text = "Leave size blank for automatic sizing. Local files are copied only when you " + (inserting ? "insert the image." : "save.") + " The original image file is kept.",
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            RequestedTheme = EditorStyle.Dark ? ElementTheme.Dark : ElementTheme.Light,
            Title = inserting ? "Insert image" : "Edit image",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = inserting ? "Insert image" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        ImageMarkup? result = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            static int? Dimension(string text, out bool valid)
            {
                text = text.Trim();
                valid = true;
                if (text.Length == 0) return null;
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 8192) return number;
                valid = false;
                return null;
            }
            var w = Dimension(width.Text, out var widthValid);
            var heightValid = true;
            var h = keepRatio.IsChecked == true ? null : Dimension(height.Text, out heightValid);
            var fromFile = FromFile();
            if (fromFile && pending is null)
            {
                args.Cancel = true;
                Problem("Choose an image file first.");
                return;
            }
            // Validated with a placeholder before anything is copied (MacImageInsertView).
            var image = new ImageMarkup(fromFile ? "assets/pending-image" : address.Text.Trim(), caption.Text, title.Text, w, h);
            var problem = !widthValid || !heightValid ? "Enter a whole-number size from 1 to 8192, or leave it blank for automatic sizing." : image.Problem();
            if (problem is not null)
            {
                args.Cancel = true;
                Problem(problem);
                return;
            }
            if (!fromFile)
            {
                result = image;
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                var file = pending!;
                var reference = await Task.Run(() => session.ImportAsset(file.Name, file.Bytes));
                result = image with { Reference = reference };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                args.Cancel = true;
                Problem(error.Message);
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        return result;
    }
}
