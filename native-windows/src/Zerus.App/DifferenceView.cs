using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// The line comparison every review shows (MacHistoryDifferenceView): an
/// "N added · M removed" summary, then every line of the comparison with
/// its before/after line numbers, "+"/"−" and the changed middle of a line
/// in bold and underlined. Nothing is truncated: rows are virtualized
/// (ItemsRepeater) so large notes stay fast, and the comparison runs off the
/// UI thread.
/// </summary>
internal sealed partial class DifferenceView : StackPanel
{
    private readonly double _maxListHeight;

    /// <param name="maxListHeight">The scrolling list's height limit.</param>
    public DifferenceView(string before, string after, double maxListHeight = 460)
    {
        _maxListHeight = maxListHeight;
        Spacing = 6;
        var status = new TextBlock { Text = "Comparing saved versions…", Style = Caption, Opacity = 0.75 };
        Children.Add(status);
        _ = LoadAsync(before ?? string.Empty, after ?? string.Empty, status);
    }

    /// <summary>The report shown, once compared (UI tests).</summary>
    internal HistoryDifferenceReport? Report { get; private set; }

    /// <summary>An expandable titled comparison, built when first expanded.</summary>
    public static Expander Expandable(string title, string before, string after, bool expanded = false, double maxListHeight = 460)
    {
        var expander = new Expander
        {
            Header = title,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = expanded,
        };
        AutomationProperties.SetName(expander, title);
        void Fill()
        {
            if (expander.Content is null) expander.Content = new DifferenceView(before, after, maxListHeight);
        }
        if (expanded) Fill();
        expander.Expanding += (_, _) => Fill();
        return expander;
    }

    private async Task LoadAsync(string before, string after, TextBlock status)
    {
        HistoryDifferenceReport report;
        try
        {
            report = await Task.Run(() => HistoryDifference.Compare(before, after));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Report = report;
        status.Text = $"{report.Added} added · {report.Removed} removed";
        AutomationProperties.SetName(status, "Comparison summary");
        if (report.Coarse)
        {
            Children.Add(new TextBlock { Text = "Large changed section shown as removed and added blocks.", Style = Caption, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        }
        if (report.Lines.Count == 0)
        {
            Children.Add(new TextBlock { Text = "Both versions are empty.", Style = Caption, Opacity = 0.75 });
            return;
        }
        var repeater = new ItemsRepeater
        {
            ItemsSource = new BindableItems(Enumerable.Range(0, report.Lines.Count).Select(index => (object)index)),
            ItemTemplate = new RowFactory(report),
        };
        var scroller = new ScrollViewer
        {
            Content = repeater,
            MaxHeight = _maxListHeight,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
        };
        AutomationProperties.SetName(scroller, "Line comparison");
        Children.Add(scroller);
    }

    /// <summary>Builds one row per comparison line, on demand.</summary>
    private sealed partial class RowFactory(HistoryDifferenceReport report) : IElementFactory
    {
        public UIElement GetElement(ElementFactoryGetArgs args) => Row(report, args.Data is int index ? index : 0);

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
        }
    }

    internal static Grid Row(HistoryDifferenceReport report, int index)
    {
        var line = report.Lines[index];
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 3, 8, 3) };
        foreach (var width in new[] { new GridLength(36), new GridLength(36), new GridLength(12), new GridLength(1, GridUnitType.Star) })
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        row.Background = line.Kind switch
        {
            HistoryDifferenceKind.Added => new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0x2F, 0x9E, 0x63)),
            HistoryDifferenceKind.Removed => new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xD8, 0x4B, 0x40)),
            _ => null,
        };
        TextBlock Cell(string text, int column, HorizontalAlignment alignment = HorizontalAlignment.Right)
        {
            var cell = new TextBlock { Text = text, FontFamily = Mono, FontSize = 12, HorizontalAlignment = alignment, Foreground = Brush("TextFillColorSecondaryBrush") };
            Grid.SetColumn(cell, column);
            row.Children.Add(cell);
            return cell;
        }
        Cell(line.Before?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty, 0);
        Cell(line.After?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty, 1);
        var sign = line.Kind switch { HistoryDifferenceKind.Added => "+", HistoryDifferenceKind.Removed => "−", _ => " " };
        Cell(sign, 2, HorizontalAlignment.Center).Foreground = line.Kind switch
        {
            HistoryDifferenceKind.Added => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2F, 0x9E, 0x63)),
            HistoryDifferenceKind.Removed => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD8, 0x4B, 0x40)),
            _ => Brush("TextFillColorSecondaryBrush"),
        };
        var text = new TextBlock { FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        // A trailing CR (CRLF files) is not shown; the line still compares exactly.
        static string Shown(string value) => value.EndsWith('\r') ? value[..^1] : value;
        if (HistoryDifference.RowHighlight(report, index) is { } highlight)
        {
            text.Inlines.Add(new Run { Text = highlight.Prefix });
            var changed = new Run { Text = highlight.Changed.Length == 0 ? " " : Shown(highlight.Changed), FontWeight = FontWeights.Bold };
            var underline = new Underline();
            underline.Inlines.Add(changed);
            text.Inlines.Add(underline);
            text.Inlines.Add(new Run { Text = Shown(highlight.Suffix) });
        }
        else
        {
            text.Text = line.Text.Length == 0 ? " " : Shown(line.Text);
        }
        Grid.SetColumn(text, 3);
        row.Children.Add(text);
        var kind = line.Kind switch { HistoryDifferenceKind.Added => "Added", HistoryDifferenceKind.Removed => "Removed", _ => "Unchanged" };
        AutomationProperties.SetName(row, $"{kind} line {line.Before ?? line.After}: {Shown(line.Text)}");
        return row;
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private static Style Caption => (Style)Application.Current.Resources["CaptionTextBlockStyle"];

    private static Brush Brush(string key) => global::Zerus.App.Editor.BlockRow.Brush(key);
}
