using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Zerus.Core.History;

namespace Zerus.App.Bulk;

/// <summary>Small builders shared by the review sheets (selection-mode
/// bulk actions, moves, Organization history, version-history settings).</summary>
internal static class BulkUi
{
    public static Brush Brush(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);

    public static TextBlock Heading(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap };

    public static TextBlock Caption(string text, double opacity = 0.75) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        TextWrapping = TextWrapping.Wrap,
        Opacity = opacity,
        IsTextSelectionEnabled = true,
    };

    /// <summary>Moves <paramref name="child"/> (e.g. a dialog's issue text,
    /// shown on every step) into <paramref name="panel"/>: an element can have
    /// only one parent, and adding it twice throws.</summary>
    public static void Adopt(Panel panel, FrameworkElement child)
    {
        if (child.Parent is Panel previous) previous.Children.Remove(child);
        panel.Children.Add(child);
    }

    public static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    public static TextBlock Error(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD8, 0x4B, 0x40)),
        IsTextSelectionEnabled = true,
    };

    /// <summary>A path with an expandable line diff (MacHistoryDifferenceView).</summary>
    public static Expander Difference(string title, string before, string after)
    {
        var text = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        var paragraph = new Paragraph();
        var report = HistoryDifference.Compare(before, after);
        var shown = 0;
        foreach (var line in report.Lines)
        {
            if (line.Kind == HistoryDifferenceKind.Same && report.Lines.Count > 60)
            {
                continue;
            }
            if (++shown > 400)
            {
                paragraph.Inlines.Add(new Run { Text = "…" });
                break;
            }
            var run = new Run { Text = (line.Kind switch { HistoryDifferenceKind.Added => "+ ", HistoryDifferenceKind.Removed => "− ", _ => "  " }) + line.Text + "\n" };
            if (line.Kind == HistoryDifferenceKind.Added) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2F, 0x9E, 0x63));
            if (line.Kind == HistoryDifferenceKind.Removed) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD8, 0x4B, 0x40));
            if (line.Kind == HistoryDifferenceKind.Same) run.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x90, 0x80, 0x80, 0x80));
            paragraph.Inlines.Add(run);
        }
        if (shown == 0)
        {
            paragraph.Inlines.Add(new Run { Text = before.Length == 0 ? "New file." : after.Length == 0 ? "Removed." : "No line changes." });
        }
        text.Blocks.Add(paragraph);
        return new Expander
        {
            Header = title,
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }

    public static ScrollViewer Scroll(UIElement content, double maxHeight) => new()
    {
        Content = content,
        MaxHeight = maxHeight,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(0, 0, 12, 0),
    };

    public static ElementTheme Theme => Models.AppSettings.Current.Appearance switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };

    public static string Plural(int count, string one, string many) => count == 1 ? "1 " + one : count.ToString(System.Globalization.CultureInfo.CurrentCulture) + " " + many;
}
