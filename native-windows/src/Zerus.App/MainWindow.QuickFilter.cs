using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Zerus.App;

/// <summary>
/// The quick filter field (MacNoteSearchField, NativeCollectionSearchBar):
/// typing filters the collection after a short pause, while clearing the
/// field or pressing Enter applies at once; a changed query ends selection
/// (<c>clearCollectionSelection</c>); each collection keeps its own query on
/// this PC (<c>MacNavigationState.collections[…].query</c>) and gets it back
/// when chosen in the sidebar; an empty result says so. Layouts show the
/// same field in their header.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _queryTimer;
    private TextBlock? _noResults;

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) => QueryTyped(sender.Text, submitted: true);

    /// <summary>The query changed in the list's or a layout's field.</summary>
    private void QueryTyped(string text, bool submitted)
    {
        if (_queryTimer is null)
        {
            _queryTimer = DispatcherQueue.CreateTimer();
            _queryTimer.Interval = TimeSpan.FromMilliseconds(150);
            _queryTimer.IsRepeating = false;
            _queryTimer.Tick += (_, _) => ApplyQuery();
        }
        _queryTimer.Stop();
        if (submitted || text.Length == 0)
        {
            ApplyQuery();
            return;
        }
        _queryTimer.Start();
    }

    private void ApplyQuery()
    {
        _queryTimer?.Stop();
        if (_bulkSelecting) ExitBulkSelection();
        if (_collection is { } collection && _library is { } library && collection.Root == library.Root)
        {
            collection.SetQuery(SearchBox.Text);
        }
        RefreshNotes(selectPath: (NoteList.SelectedItem as Models.NoteItem)?.Note.Path);
    }

    /// <summary>Choosing a collection in the sidebar brings back its query.</summary>
    private void RestoreQuery()
    {
        _queryTimer?.Stop();
        if (CollectionFiltersForList() is null || _collection is not { } collection) return;
        var stored = collection.Query;
        if (!string.Equals(SearchBox.Text, stored, StringComparison.Ordinal)) SearchBox.Text = stored;
    }

    /// <summary>"No Results" for a query that matches nothing
    /// (ContentUnavailableView.search), and the layout's field kept in step.</summary>
    private void ShowQueryResult(int count)
    {
        var query = SearchBox.Text.Trim();
        if (_noResults is null)
        {
            if (count > 0 || query.Length == 0) return;
            _noResults = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(16, 48, 16, 0),
                IsHitTestVisible = false,
                Foreground = Zerus.App.Editor.BlockRow.Brush("TextFillColorSecondaryBrush"),
            };
            Grid.SetRow(_noResults, 2);
            ListPane.Children.Add(_noResults);
        }
        var empty = count == 0 && query.Length > 0;
        _noResults.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            _noResults.Inlines.Clear();
            _noResults.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"No Results for “{query}”", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16 });
            _noResults.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
            _noResults.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "Check the spelling or try a new search." });
        }
    }
}
