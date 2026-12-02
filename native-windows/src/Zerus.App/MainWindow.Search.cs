using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Search Everything (macOS ⌘F, MacSearchView): ranked, typo-tolerant
/// search over notes with kind, folder, date and archive filters, recent
/// results when the query is empty, highlighted matches and a preview.
/// </summary>
public sealed partial class MainWindow
{
    private readonly SearchEngine _search = new();
    private SearchRecents _recents = new();
    private string? _searchIndexedRoot;
    private bool _searchIndexStale = true;
    private bool _buildingSearchFilters;

    private void AddSearchShortcuts()
    {
        if (Content is not UIElement root) return;
        var accelerator = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = VirtualKey.F };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            OpenSearch();
        };
        root.KeyboardAccelerators.Add(accelerator);
    }

    private void SearchEverything_Click(object sender, RoutedEventArgs e) => OpenSearch();

    /// <summary>Marks the index stale after the library changed.</summary>
    private void InvalidateSearch() => _searchIndexStale = true;

    private void OpenSearch()
    {
        if (_library is not { } library) return;
        if (_searchIndexStale || _searchIndexedRoot != library.Root)
        {
            _search.Rebuild(library.All);
            IndexLinksAndFiles(library);
            IndexExternalNotes();
            try
            {
                // Tasks are searchable like on the Mac (NativeSearchTaskSource).
                var data = Zerus.Core.Tasks.TaskStore.Load(library.Root);
                _search.ReplaceTasks(data.Tasks.Select(task => new SearchTaskSource(
                    task.Id, task.Title, task.Category, Zerus.Core.Tasks.TaskViews.ListName(data, task.ListId), task.Priority,
                    task.ScheduledDay(TimeZoneInfo.Local), task.DueDate, task.Completed,
                    (task.UpdatedAt ?? task.CreatedAt).ToUnixTimeMilliseconds())).ToList());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                App.Log(error);
            }
            _searchIndexedRoot = library.Root;
            _searchIndexStale = false;
            _recents = new SearchRecents(_tabs.SearchRecents);
        }
        _buildingSearchFilters = true;
        if (SearchKind.Items.Count == 0)
        {
            SearchKind.Items.Add(new ComboBoxItem { Content = "Everything", Tag = null });
            foreach (var kind in new[] { Zerus.Core.Search.SearchKind.Notes, Zerus.Core.Search.SearchKind.External, Zerus.Core.Search.SearchKind.Files, Zerus.Core.Search.SearchKind.Links, Zerus.Core.Search.SearchKind.Tasks })
            {
                SearchKind.Items.Add(new ComboBoxItem { Content = SearchKinds.DisplayName(kind), Tag = kind });
            }
            SearchKind.SelectedIndex = 0;
            foreach (var (days, label) in new[] { (0, "Any time"), (7, "Last 7 days"), (30, "Last 30 days"), (365, "Last year") })
            {
                SearchDays.Items.Add(new ComboBoxItem { Content = label, Tag = days });
            }
            SearchDays.SelectedIndex = 0;
            FillSearchTaskFilters();
        }
        _buildingSearchFilters = false;
        EnsureSearchRefresh();
        SearchOverlay.Visibility = Visibility.Visible;
        if (!App.Automation)
        {
            SearchQuery.Focus(FocusState.Keyboard);
            SearchQuery.SelectAll();
        }
        RunSearch();
    }

    private void CloseSearch()
    {
        SearchOverlay.Visibility = Visibility.Collapsed;
        Editor.Focus(FocusState.Programmatic);
    }

    private void SearchOverlay_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // A click outside the panel closes it.
        if (ReferenceEquals(e.OriginalSource, SearchOverlay)) CloseSearch();
    }

    private void SearchQuery_TextChanging(TextBox sender, TextBoxTextChangingEventArgs args) => RunSearch();

    private void SearchFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_buildingSearchFilters) RunSearch();
    }

    private void SearchQuery_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var count = SearchResults.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down when count > 0:
                e.Handled = true;
                SearchResults.SelectedIndex = Math.Min(count - 1, SearchResults.SelectedIndex + 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
                break;
            case VirtualKey.Up when count > 0:
                e.Handled = true;
                SearchResults.SelectedIndex = Math.Max(0, SearchResults.SelectedIndex - 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
                break;
            case VirtualKey.Enter when (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0:
                // Ctrl+Enter: Ask your notes (MacSearchView localAsk).
                e.Handled = true;
                AskFromSearch();
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                if ((SearchResults.SelectedItem as ListViewItem)?.Tag is SearchHit hit) OpenHit(hit);
                else if ((SearchResults.SelectedItem as ListViewItem)?.Tag is AskRow) AskFromSearch();
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                CloseSearch();
                break;
        }
    }

    private void RunSearch()
    {
        if (_library is null || SearchOverlay.Visibility != Visibility.Visible) return;
        var filters = new SearchFilters
        {
            Kind = (SearchKind.SelectedItem as ComboBoxItem)?.Tag as Zerus.Core.Search.SearchKind?,
            Days = (SearchDays.SelectedItem as ComboBoxItem)?.Tag is int days ? days : 0,
            IncludeArchived = SearchArchived.IsChecked == true,
            Folder = (SearchFolder.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty,
            Property = SearchPropertyFilter,
            Value = SearchPropertyFilter.Length == 0 ? string.Empty : SearchValue.Text.Trim(),
            Status = SearchTaskFilter(SearchStatus),
            Priority = SearchTaskFilter(SearchPriority),
        };
        SearchResult result;
        try
        {
            result = _search.Search(SearchQuery.Text, filters, _recents.Items, limit: 80);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            SearchSummary.Text = error.Message;
            return;
        }
        // Folder filter choices come from the results' folders.
        _buildingSearchFilters = true;
        RefillSearchChoices(SearchFolder, "All folders", result.Folders.ToList());
        FillSearchProperties(result);
        ShowSearchTaskFilters();
        _buildingSearchFilters = false;

        SearchSummary.Text = result.BrowsingRecent
            ? (result.Hits.Count == 0 ? "Type to search your vault." : "Recent")
            : result.Total == 1 ? "1 result" : $"{result.Total} results";
        SearchResults.Items.Clear();
        foreach (var hit in result.Hits)
        {
            var row = new StackPanel { Spacing = 2, Padding = new Thickness(2, 6, 2, 6) };
            row.Children.Add(Highlighted(hit.Item.Title, hit.TitleHighlights, bold: true));
            var subtitle = Highlighted(hit.Subtitle, hit.SubtitleHighlights, bold: false);
            subtitle.FontSize = 12;
            subtitle.Opacity = 0.75;
            subtitle.MaxLines = 2;
            row.Children.Add(subtitle);
            SearchResults.Items.Add(new ListViewItem { Content = row, Tag = hit });
        }
        AddAskRow(SearchQuery.Text);
        if (SearchResults.Items.Count > 0) SearchResults.SelectedIndex = 0;
        else ShowSearchPreview(null);
        OpenTestSearchResult();
    }

    private static TextBlock Highlighted(string text, IReadOnlyList<Zerus.Core.Search.TextRange> ranges, bool bold)
    {
        var block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = bold ? TextWrapping.NoWrap : TextWrapping.Wrap };
        if (bold) block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var position = 0;
        foreach (var range in ranges.Where(range => range.Start >= 0 && range.Start + range.Length <= text.Length).OrderBy(range => range.Start))
        {
            if (range.Start < position) continue;
            if (range.Start > position) block.Inlines.Add(new Run { Text = text[position..range.Start] });
            block.Inlines.Add(new Run { Text = text.Substring(range.Start, range.Length), Foreground = global::Zerus.App.Editor.BlockRow.Brush("AccentTextFillColorPrimaryBrush"), FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            position = range.Start + range.Length;
        }
        if (position < text.Length) block.Inlines.Add(new Run { Text = text[position..] });
        return block;
    }

    private void SearchResults_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowSearchPreview((SearchResults.SelectedItem as ListViewItem)?.Tag as SearchHit);

    private void SearchResults_ItemClick(object sender, ItemClickEventArgs e) => OpenSearchRow(e.ClickedItem);

    /// <summary>A clicked result row (also the <c>ZERUS_TEST_SEARCH_OPEN</c> hook).</summary>
    private void OpenSearchRow(object? item)
    {
        if ((item as ListViewItem)?.Tag is SearchHit hit) OpenHit(hit);
        else if ((item as ListViewItem)?.Tag is AskRow) AskFromSearch();
    }

    private void ShowSearchPreview(SearchHit? hit)
    {
        SearchPreviewTitle.Text = hit?.Item.Title ?? string.Empty;
        SearchPreviewPath.Text = hit?.Item.Location ?? string.Empty;
        var preview = hit?.Item.Preview ?? string.Empty;
        SearchPreviewText.Text = preview.Length > 6000 ? preview[..6000] + "…" : preview;
    }

    /// <summary>Opens a result and records it in recent searches.</summary>
    private void OpenHit(SearchHit hit)
    {
        _recents.Visited(hit.Item.Id);
        _tabs.SearchRecents = [.. _recents.Items];
        SaveTabs();
        CloseSearch();
        if (TryOpenLinkHit(hit)) return;
        switch (hit.Item.Target)
        {
            case SearchTarget.Note:
                ActivateNotePath(hit.Item.TargetId);
                break;
            case SearchTarget.External:
                LinkUi.Fire(ShowExternalHitAsync(hit.Item.TargetId));
                break;
            case SearchTarget.Task:
                if (FolderList.ItemsSource is BindableItems folders && folders.OfType<FolderItem>().FirstOrDefault(item => item.Kind == CollectionKind.Tasks) is { } tasks)
                {
                    FolderList.SelectedItem = tasks;
                }
                break;
            case SearchTarget.File when _library is { } library:
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{Path.Combine(library.Root, hit.Item.TargetId.Replace('/', Path.DirectorySeparatorChar))}\"")?.Dispose();
                break;
        }
    }
}
