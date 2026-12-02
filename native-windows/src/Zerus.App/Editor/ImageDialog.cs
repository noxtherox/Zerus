using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Insert image / Edit image (MacImageEditView): address (a web
/// address or a vault file, with "Choose file…" importing into assets/),
/// description, title and an optional size. Leaving the size blank keeps
/// automatic sizing; the original file is never changed.</summary>
internal static class ImageDialog
{
    public static async Task<ImageMarkup?> ShowAsync(FrameworkElement owner, ImageMarkup? current, string root)
    {
        if (owner.XamlRoot is null) return null;
        var address = new TextBox { Header = "Image address", Text = current?.Reference ?? string.Empty, PlaceholderText = "https://… or assets/picture.png" };
        var choose = new Button { Content = "Choose file…", VerticalAlignment = VerticalAlignment.Bottom };
        var caption = new TextBox { Header = "Description", Text = current?.Caption ?? string.Empty };
        var title = new TextBox { Header = "Title", Text = current?.Title ?? string.Empty };
        var width = new TextBox { Header = "Width (px)", Text = current?.Width?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Width = 120 };
        var height = new TextBox { Header = "Height (px)", Text = current?.Height?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, Width = 120 };
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed };
        var addressRow = new Grid { ColumnSpacing = 8 };
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addressRow.Children.Add(address);
        Grid.SetColumn(choose, 1);
        addressRow.Children.Add(choose);
        var size = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        size.Children.Add(width);
        size.Children.Add(height);
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(addressRow);
        panel.Children.Add(caption);
        panel.Children.Add(title);
        panel.Children.Add(size);
        panel.Children.Add(new TextBlock { Text = "Leave size blank for automatic sizing. The original image file is kept.", FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(issue);
        choose.Click += async (_, _) =>
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(owner.XamlRoot.ContentIslandEnvironment.AppWindowId);
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" }) picker.FileTypeFilter.Add(extension);
                var picked = await picker.PickSingleFileAsync();
                if (picked is null) return;
                var name = NoteOperations.ImportName(Path.GetFileName(picked.Path));
                var path = await Task.Run(() => NoteOperations.ImportAsset(root, name, File.ReadAllBytes(picked.Path)));
                address.Text = NoteOperations.EncodedPath(path);
                if (caption.Text.Length == 0) caption.Text = Path.GetFileNameWithoutExtension(picked.Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = current is null ? "Insert image" : "Edit image",
            Content = panel,
            PrimaryButtonText = current is null ? "Insert" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        ImageMarkup? result = null;
        dialog.PrimaryButtonClick += (_, args) =>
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
            var h = Dimension(height.Text, out var heightValid);
            var image = new ImageMarkup(address.Text.Trim(), caption.Text, title.Text, w, h);
            var problem = !widthValid || !heightValid ? "Enter a whole-number size from 1 to 8192, or leave it blank for automatic sizing." : image.Problem();
            if (problem is not null)
            {
                args.Cancel = true;
                issue.Text = problem;
                issue.Visibility = Visibility.Visible;
                return;
            }
            result = image;
        };
        await dialog.ShowAsync();
        return result;
    }
}
