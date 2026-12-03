using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Search Everything's click-to-preview and empty state (MacSearchView
/// <c>activate</c>/<c>close</c>/<c>emptyState</c>): the panel opens as a
/// single result list; the first click on a result shows its preview beside
/// the list, a second click on the previewed row opens it (Enter always
/// opens). Esc hides a shown preview before closing search. A new query or
/// filter hides the preview again. With no results the list says "Search
/// across your workspace" (nothing typed) or "No results / Try fewer words
/// or remove a filter."
/// </summary>
public sealed partial class MainWindow
{
    private bool _searchPreviewing;
    private string? _searchPreviewedId;
    private (string Query, SearchFilters Filters)? _searchPreviewFor;

    /// <summary>A result row clicked: preview it, or open it when it is the previewed row.</summary>
    private void ActivateSearchRow(object? item)
    {
        if (item is not ListViewItem { Tag: SearchHit hit } row)
        {
            OpenSearchRow(item);
            return;
        }
        if (_searchPreviewing && _searchPreviewedId == hit.Item.Id)
        {
            OpenHit(hit);
            return;
        }
        _searchPreviewedId = hit.Item.Id;
        SearchResults.SelectedItem = row;
        SetSearchPreviewing(true);
    }

    /// <summary>Esc: hides a shown preview, else closes search.</summary>
    private void HideSearchPreviewOrClose()
    {
        if (SearchPreviewShown)
        {
            SetSearchPreviewing(false);
            if (!App.Automation) SearchQuery.Focus(FocusState.Programmatic);
            return;
        }
        CloseSearch();
    }

    private bool SearchPreviewShown => _searchPreviewing && SearchResults.SelectedItem is ListViewItem { Tag: SearchHit };

    private void SetSearchPreviewing(bool value)
    {
        _searchPreviewing = value;
        if (!value) _searchPreviewedId = null;
        UpdateSearchLayout();
    }

    /// <summary>The preview column only while previewing a result (the Mac's 640/940-wide panel).</summary>
    private void UpdateSearchLayout()
    {
        var shows = SearchPreviewShown;
        SearchPreviewPane.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(SearchResults, shows ? 1 : 2);
        SearchPanel.ColumnDefinitions[1].Width = shows ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SearchPanel.ColumnSpacing = shows ? 16 : 0;
        SearchPanel.MaxWidth = shows ? 980 : 680;
        ToolTipService.SetToolTip(SearchQuery, shows ? "Esc hides the preview" : null);
    }

    /// <summary>Keyboard moves keep previewing, now the newly selected row.</summary>
    private void SearchSelectionMoved()
    {
        if (_searchPreviewing) _searchPreviewedId = ((SearchResults.SelectedItem as ListViewItem)?.Tag as SearchHit)?.Item.Id;
    }

    /// <summary>After a search ran: a changed query or filter hides the
    /// preview (MacSearchView <c>onChange(of: model.query/filters)</c>);
    /// re-runs with the same ones (more results, an index refresh) keep it.</summary>
    private void SearchRan(string query, SearchFilters filters, SearchResult result)
    {
        if (_searchPreviewFor is not { } previous || previous.Query != query || previous.Filters != filters)
        {
            _searchPreviewing = false;
            _searchPreviewedId = null;
        }
        _searchPreviewFor = (query, filters);
        if (result.Hits.Count == 0) AddSearchEmptyState(result.BrowsingRecent);
        PreviewTestSearchResult();
    }

    /// <summary>
    /// UI tests: <c>ZERUS_TEST_SEARCH_PREVIEW=&lt;title&gt;[|again|esc|esc2]</c>
    /// (with <c>ZERUS_TEST_SEARCH</c>) clicks the first result with that
    /// title through the click path, then optionally clicks it again
    /// (opens), or presses Esc once (hides the preview) or twice (closes).
    /// </summary>
    private string? _testSearchPreview = App.Automation ? Environment.GetEnvironmentVariable("ZERUS_TEST_SEARCH_PREVIEW") : null;

    private void PreviewTestSearchResult()
    {
        if (_testSearchPreview is not { Length: > 0 } value) return;
        var parts = value.Split('|');
        var row = SearchResults.Items.OfType<ListViewItem>().FirstOrDefault(item =>
            item.Tag is SearchHit hit && string.Equals(hit.Item.Title, parts[0], StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        _testSearchPreview = null;
        var then = parts.Length > 1 ? parts[1] : string.Empty;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            ActivateSearchRow(row);
            if (then == "again") ActivateSearchRow(row);
            for (var count = then switch { "esc" => 1, "esc2" => 2, _ => 0 }; count > 0; count--) HideSearchPreviewOrClose();
        });
    }

    /// <summary>Search closed: it reopens as a list.</summary>
    private void SearchClosed()
    {
        _searchPreviewFor = null;
        SetSearchPreviewing(false);
    }

    private void AddSearchEmptyState(bool browsingRecent)
    {
        var title = browsingRecent ? "Search across your workspace" : "No results";
        var panel = new StackPanel { Spacing = 8, Padding = new Thickness(40, 60, 40, 60), HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.Children.Add(new FontIcon { Glyph = "", FontSize = 26, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = browsingRecent ? "Notes, tasks, saved links, PDF/text file contents and connected external Markdown." : "Try fewer words or remove a filter.",
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var row = new ListViewItem
        {
            Content = panel,
            Tag = new SearchGroupHeader(),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
            IsTabStop = false,
        };
        AutomationProperties.SetName(row, title);
        SearchResults.Items.Add(row);
    }
}
