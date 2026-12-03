using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Zerus.App;

/// <summary>
/// Export feedback (MacNoteExportView): the exported file name, Show in File
/// Explorer, the content that could not be fully included, and Export again….
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Shows the result; true when Export again… was chosen.</summary>
    private async Task<bool> ExportResultAsync(string title, string path, IReadOnlyList<string> warnings)
    {
        if (Content?.XamlRoot is not { } root) return false;
        var panel = new StackPanel { Spacing = 10, MinWidth = 420, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
        var exported = new TextBlock { Text = "✓ Exported " + Path.GetFileName(path), IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
        ToolTipService.SetToolTip(exported, path);
        panel.Children.Add(exported);
        var shown = new TextBlock { Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        var reveal = new Button { Content = "Show in File Explorer" };
        reveal.Click += (_, _) =>
        {
            // UI tests report the request instead of opening a File Explorer window.
            if (App.Automation)
            {
                shown.Text = "File Explorer: " + path;
                shown.Visibility = Visibility.Visible;
                return;
            }
            Links.LinkUi.ShowInExplorer(path);
        };
        panel.Children.Add(reveal);
        panel.Children.Add(shown);
        if (warnings.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Some content could not be fully included:", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            var list = new StackPanel { Spacing = 6 };
            foreach (var warning in warnings)
            {
                list.Children.Add(new TextBlock { Text = warning, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
            }
            panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 120 });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Export note",
            Content = panel,
            PrimaryButtonText = "Export again…",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = Bulk.BulkUi.Theme,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
