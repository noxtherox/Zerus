using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.History;
using Zerus.Core.Properties;

namespace Zerus.App.Properties;

/// <summary>
/// Connects the windows of a vault for folder property and relation changes
/// (MacWorkspace <c>commitSchemaMaintenance</c> peers): before planning, every
/// window on the vault saves its open note; after applying, each one reloads
/// changed notes and its inspector. Also builds the shared review panel
/// (MacSchemaReviewView, MacRelationRepairView).
/// </summary>
internal static class PropertiesUi
{
    private sealed record Peer(object Owner, Func<string, Task<bool>> Save, Func<string, Task> Changed, Action<string> Layout);

    private static readonly List<Peer> Peers = [];

    public static void Register(object owner, Func<string, Task<bool>> save, Func<string, Task> changed, Action<string> layout) =>
        Peers.Add(new Peer(owner, save, changed, layout));

    public static void Unregister(object owner) => Peers.RemoveAll(peer => ReferenceEquals(peer.Owner, owner));

    /// <summary>Saves the open note of every window on <paramref name="root"/>;
    /// false when one cannot be saved (conflict or failed save).</summary>
    public static async Task<bool> SaveAllAsync(string root)
    {
        foreach (var peer in Peers.ToList())
        {
            if (!await peer.Save(root)) return false;
        }
        return true;
    }

    public static async Task ChangedAsync(string root)
    {
        foreach (var peer in Peers.ToList()) await peer.Changed(root);
    }

    /// <summary>The shared inspector layout changed (another window or Settings).</summary>
    public static void LayoutChanged(string root)
    {
        foreach (var peer in Peers.ToList()) peer.Layout(root);
    }

    public static Brush Theme(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);

    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = Theme("TextFillColorSecondaryBrush"),
        IsTextSelectionEnabled = true,
    };

    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        Margin = new Thickness(0, 8, 0, 2),
    };

    public static TextBlock Issue() => new()
    {
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed),
        IsTextSelectionEnabled = true,
    };

    /// <summary>Summaries, notes with value changes (each with its line
    /// differences) and issues of a review.</summary>
    public static StackPanel ReviewPanel(SchemaReview review, string emptySummary, string notesHeading)
    {
        var panel = new StackPanel { Spacing = 6 };
        if (review.Summaries.Count == 0)
        {
            panel.Children.Add(Heading(emptySummary));
        }
        foreach (var summary in review.Summaries)
        {
            panel.Children.Add(new TextBlock { Text = "• " + summary, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }
        var notes = review.NoteChanges;
        if (notes.Count > 0)
        {
            panel.Children.Add(Heading($"{notesHeading} ({notes.Count})"));
            foreach (var change in notes)
            {
                panel.Children.Add(Difference(change));
            }
        }
        if (review.Issues.Count > 0)
        {
            panel.Children.Add(Heading($"Needs attention ({review.Issues.Count})"));
            foreach (var issue in review.Issues)
            {
                var row = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 4) };
                row.Children.Add(new TextBlock { Text = issue.Name + " · " + issue.Path, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                row.Children.Add(Caption(issue.Reason));
                panel.Children.Add(row);
            }
        }
        return panel;
    }

    /// <summary>An expandable note row with its changed lines (MacHistoryDifferenceView).</summary>
    public static Expander Difference(VaultFileChange change)
    {
        var text = new RichTextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap };
        var expander = new Expander
        {
            Header = change.Path,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = text,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(expander, change.Path);
        expander.Expanding += (_, _) =>
        {
            if (text.Blocks.Count > 0) return;
            var report = HistoryDifference.Compare(change.Before ?? string.Empty, change.After ?? string.Empty);
            var paragraph = new Paragraph();
            var shown = 0;
            foreach (var line in report.Lines.Where(line => line.Kind != HistoryDifferenceKind.Same))
            {
                if (++shown > 400) break;
                var run = new Run { Text = (line.Kind == HistoryDifferenceKind.Added ? "+ " : "− ") + line.Text };
                run.Foreground = new SolidColorBrush(line.Kind == HistoryDifferenceKind.Added ? Microsoft.UI.Colors.SeaGreen : Microsoft.UI.Colors.IndianRed);
                paragraph.Inlines.Add(run);
                paragraph.Inlines.Add(new LineBreak());
            }
            if (shown == 0) paragraph.Inlines.Add(new Run { Text = "No line changes." });
            text.Blocks.Add(paragraph);
        };
        return expander;
    }
}
