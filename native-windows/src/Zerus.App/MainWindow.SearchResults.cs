using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using Zerus.Core.Search;
using BlockRow = Zerus.App.Editor.BlockRow;

namespace Zerus.App;

/// <summary>
/// Search Everything's result list and preview (MacSearchView
/// <c>resultList</c>/<c>resultPreview</c>): rows grouped under the Mac's
/// headings with their counts (a "Recent" group with "Clear" while browsing
/// recents), "Show more results" past each page of 80, the filter row's
/// "Reset", and a formatted Markdown preview (MacSearchMarkdown). Group
/// headers and "Show more" are <see cref="ListViewItem"/>s whose tags are not
/// <see cref="SearchHit"/>s, so result rows keep their tags.
/// </summary>
public sealed partial class MainWindow
{
    private int _searchLimit = SearchEngine.PageSize;
    private HyperlinkButton? _searchReset;

    /// <summary>Tag of a group heading row (not selectable).</summary>
    private sealed class SearchGroupHeader;

    /// <summary>Tag of the "Show more results" row.</summary>
    private sealed class SearchMoreRow;

    private static bool SearchRowSelectable(object? row) => (row as ListViewItem)?.Tag is not SearchGroupHeader;

    /// <summary>The Mac's trailing "Reset", shown while any filter is set.</summary>
    private void EnsureSearchReset()
    {
        if (_searchReset is not null) return;
        _searchReset = new HyperlinkButton { Content = "Reset", Padding = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_searchReset, "Reset filters");
        ToolTipService.SetToolTip(_searchReset, "Reset filters");
        _searchReset.Click += (_, _) => ResetSearchFilters();
        SearchFilterBar.Children.Add(_searchReset);
        SearchFilterBar.Trailing = _searchReset;
    }

    /// <summary><c>model.filters = .init()</c>: every filter back to its default.</summary>
    private void ResetSearchFilters()
    {
        _buildingSearchFilters = true;
        foreach (var box in new[] { SearchKind, SearchDays, SearchFolder, SearchProperty, SearchStatus, SearchPriority })
        {
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }
        SearchValue.Text = string.Empty;
        SearchValue.Visibility = Visibility.Collapsed;
        SearchArchived.IsChecked = false;
        _buildingSearchFilters = false;
        RunSearch();
    }

    /// <summary><c>MacSearchModel.more()</c>: one more page, keeping the selection.</summary>
    private void ShowMoreSearchResults()
    {
        var selected = ((SearchResults.SelectedItem as ListViewItem)?.Tag as SearchHit)?.Item.Id;
        _searchLimit += SearchEngine.PageSize;
        RunSearchPage(selected);
    }

    /// <summary><c>MacSearchModel.clearRecent()</c>.</summary>
    private void ClearSearchRecents()
    {
        _recents.Clear();
        _tabs.SearchRecents = [];
        SaveTabs();
        RunSearch();
    }

    /// <summary>Fills the list: grouped rows, then "Show more results" when
    /// more matches exist than are listed.</summary>
    private void AddSearchRows(SearchResult result)
    {
        foreach (var group in SearchMarkdown.Groups(result))
        {
            SearchResults.Items.Add(SearchGroupRow(group, result.BrowsingRecent));
            foreach (var hit in group.Hits) SearchResults.Items.Add(SearchHitRow(hit));
        }
        if (result.Total > result.Hits.Count)
        {
            var more = new HyperlinkButton { Content = "Show more results", FontSize = 12, Padding = new Thickness(4, 2, 4, 2) };
            more.Click += (_, _) => ShowMoreSearchResults();
            var item = new ListViewItem { Content = more, Tag = new SearchMoreRow(), MinHeight = 0, Padding = new Thickness(8, 4, 8, 4) };
            AutomationProperties.SetName(item, "Show more results");
            SearchResults.Items.Add(item);
        }
    }

    private ListViewItem SearchGroupRow(SearchGroup group, bool recent)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = group.Title.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = BlockRow.Brush("TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        FrameworkElement trailing;
        if (recent)
        {
            var clear = new HyperlinkButton { Content = "Clear", FontSize = 11, Padding = new Thickness(4, 0, 4, 0), MinHeight = 0 };
            AutomationProperties.SetName(clear, "Clear recent searches");
            ToolTipService.SetToolTip(clear, "Clear recent searches");
            clear.Click += (_, _) => ClearSearchRecents();
            trailing = clear;
        }
        else
        {
            trailing = new TextBlock
            {
                Text = group.Hits.Count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                FontSize = 11,
                Foreground = BlockRow.Brush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        Grid.SetColumn(trailing, 1);
        row.Children.Add(trailing);
        var item = new ListViewItem
        {
            Content = row,
            Tag = new SearchGroupHeader(),
            MinHeight = 0,
            Padding = new Thickness(12, 10, 12, 3),
            IsTabStop = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(item, recent ? group.Title : $"{group.Title}, {group.Hits.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)}");
        AutomationProperties.SetHeadingLevel(item, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return item;
    }

    private static ListViewItem SearchHitRow(SearchHit hit)
    {
        var row = new StackPanel { Spacing = 2, Padding = new Thickness(2, 6, 2, 6) };
        row.Children.Add(Highlighted(hit.Item.Title, hit.TitleHighlights, bold: true));
        var subtitle = Highlighted(hit.Subtitle, hit.SubtitleHighlights, bold: false);
        subtitle.FontSize = 12;
        subtitle.Opacity = 0.75;
        subtitle.MaxLines = 2;
        row.Children.Add(subtitle);
        var item = new ListViewItem { Content = row, Tag = hit };
        AutomationProperties.SetName(item, hit.Item.Title);
        return item;
    }

    /// <summary>Moves the selection by <paramref name="direction"/>, over headings.</summary>
    private void MoveSearchSelection(int direction)
    {
        var count = SearchResults.Items.Count;
        var index = SearchResults.SelectedIndex;
        for (var next = index + direction; next >= 0 && next < count; next += direction)
        {
            if (!SearchRowSelectable(SearchResults.Items[next])) continue;
            SearchResults.SelectedIndex = next;
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
            return;
        }
    }

    /// <summary>Selects the row for <paramref name="id"/>, else the first selectable row.</summary>
    private void SelectSearchRow(string? id)
    {
        var rows = SearchResults.Items.OfType<ListViewItem>().ToList();
        var row = (id is null ? null : rows.FirstOrDefault(item => (item.Tag as SearchHit)?.Item.Id == id))
            ?? rows.FirstOrDefault(item => item.Tag is SearchHit)
            ?? rows.FirstOrDefault(SearchRowSelectable);
        if (row is null)
        {
            ShowSearchPreview(null);
            return;
        }
        SearchResults.SelectedItem = row;
        if (id is not null) SearchResults.ScrollIntoView(row);
    }

    /// <summary>A heading clicked keeps the previous selection.</summary>
    private bool RejectSearchHeading(SelectionChangedEventArgs e)
    {
        if (SearchRowSelectable(SearchResults.SelectedItem)) return false;
        var previous = e.RemovedItems.FirstOrDefault(SearchRowSelectable);
        if (previous is not null) SearchResults.SelectedItem = previous;
        else MoveSearchSelection(1);
        return true;
    }

    // MARK: Preview (MacSearchView.resultPreview / MacSearchMarkdown)

    private void ShowSearchPreview(SearchHit? hit)
    {
        SearchPreviewBody.Children.Clear();
        SearchPreviewTitle.Text = hit?.Item.Title ?? string.Empty;
        SearchPreviewPath.Text = hit is null ? string.Empty : SearchMarkdown.Label(hit.Item);
        if (hit is null) return;
        var item = hit.Item;
        var properties = item.Properties.Where(entry => entry.Value.Count > 0).OrderBy(entry => entry.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (properties.Count > 0)
        {
            var pills = new SearchFilterPanel { Spacing = 5, RowSpacing = 5 };
            foreach (var (key, values) in properties)
            {
                var text = new TextBlock { FontSize = 11.5, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
                text.Inlines.Add(new Run { Text = key + " ", Foreground = BlockRow.Brush("TextFillColorSecondaryBrush") });
                text.Inlines.Add(new Run { Text = string.Join(", ", values) });
                pills.Children.Add(new Border
                {
                    Child = text,
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(5),
                    Background = BlockRow.Brush("SubtleFillColorSecondaryBrush"),
                });
            }
            SearchPreviewBody.Children.Add(pills);
        }
        if (item.Issue is { } issue) SearchPreviewBody.Children.Add(PreviewNotice(issue));
        if (item.Draft) SearchPreviewBody.Children.Add(PreviewNotice("Includes an unsaved local draft."));
        var blocks = SearchMarkdown.Blocks(SearchMarkdown.Body(item), item.Title);
        if (blocks.Count == 0)
        {
            SearchPreviewBody.Children.Add(new TextBlock { Text = "No body content.", Foreground = BlockRow.Brush("TextFillColorSecondaryBrush") });
            return;
        }
        foreach (var block in blocks) SearchPreviewBody.Children.Add(PreviewBlock(block));
    }

    private static TextBlock PreviewNotice(string text) => new()
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Foreground = BlockRow.Brush("SystemFillColorCautionBrush"),
    };

    private static readonly double[] PreviewHeadingSizes = [18, 16, 14.5, 14, 14, 14];

    private static FrameworkElement PreviewBlock(SearchPreviewBlock block)
    {
        var muted = BlockRow.Brush("TextFillColorSecondaryBrush");
        switch (block.Kind)
        {
            case SearchPreviewBlockKind.Heading:
                var heading = PreviewText(block.Text);
                heading.FontSize = PreviewHeadingSizes[Math.Clamp(block.Level, 1, 6) - 1];
                heading.FontWeight = FontWeights.SemiBold;
                heading.Margin = new Thickness(0, 4, 0, 0);
                return heading;
            case SearchPreviewBlockKind.Bullet:
                return PreviewListRow(new TextBlock { Text = "•", Foreground = muted }, PreviewText(block.Text), block.Depth);
            case SearchPreviewBlockKind.Check:
                var text = PreviewText(block.Text);
                if (block.Done)
                {
                    text.TextDecorations = TextDecorations.Strikethrough;
                    text.Foreground = muted;
                }
                var box = new FontIcon
                {
                    Glyph = block.Done ? "" : "",
                    FontSize = 13,
                    Margin = new Thickness(0, 3, 0, 0),
                    Foreground = block.Done ? BlockRow.Brush("AccentTextFillColorPrimaryBrush") : muted,
                };
                AutomationProperties.SetName(box, block.Done ? "Completed" : "Not completed");
                return PreviewListRow(box, text, block.Depth);
            case SearchPreviewBlockKind.Quote:
                var quote = PreviewText(block.Text);
                quote.Foreground = muted;
                return new Border
                {
                    Child = quote,
                    Padding = new Thickness(10, 0, 0, 0),
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    BorderBrush = BlockRow.Brush("DividerStrokeColorDefaultBrush"),
                };
            case SearchPreviewBlockKind.Code:
                return new Border
                {
                    Child = new TextBlock
                    {
                        Text = block.Text,
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(6),
                    Background = BlockRow.Brush("SubtleFillColorSecondaryBrush"),
                };
            case SearchPreviewBlockKind.Rule:
                return new Border { Height = 1, Margin = new Thickness(0, 4, 0, 4), Background = BlockRow.Brush("DividerStrokeColorDefaultBrush") };
            default:
                return PreviewText(block.Text);
        }
    }

    private static Grid PreviewListRow(FrameworkElement marker, TextBlock text, int depth)
    {
        var row = new Grid { ColumnSpacing = 6, Margin = new Thickness(depth * 14, 0, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        marker.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(marker);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private static readonly FontFamily PreviewMono = new("Cascadia Mono, Consolas");

    /// <summary>A selectable, wrapping paragraph of styled inline runs.</summary>
    private static TextBlock PreviewText(string markdown)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        foreach (var inline in SearchMarkdown.Inline(markdown))
        {
            var run = new Run { Text = inline.Text };
            if (inline.Style.HasFlag(SearchInlineStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
            if (inline.Style.HasFlag(SearchInlineStyle.Italic)) run.FontStyle = FontStyle.Italic;
            if (inline.Style.HasFlag(SearchInlineStyle.Code)) run.FontFamily = PreviewMono;
            if (inline.Style.HasFlag(SearchInlineStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;
            if (inline.Style.HasFlag(SearchInlineStyle.Link))
            {
                run.Foreground = BlockRow.Brush("AccentTextFillColorPrimaryBrush");
                run.TextDecorations |= TextDecorations.Underline;
            }
            block.Inlines.Add(run);
        }
        return block;
    }
}
