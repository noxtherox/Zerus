using Microsoft.UI.Xaml.Controls;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core.Links.External;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// External notes in Search Everything (macOS MacSearchModel external pass,
/// <c>NativeExternalSearchRecord</c>): after the vault index is ready, every
/// tracked Markdown file (or its kept recovery draft) is read in the
/// background and indexed as "External notes"; a result opens it in the
/// External Notes view.
/// </summary>
public sealed partial class MainWindow
{
    private CancellationTokenSource? _externalIndexing;

    /// <summary>
    /// UI tests: <c>ZERUS_TEST_SEARCH_OPEN=&lt;target or title&gt;</c> (with
    /// <c>ZERUS_TEST_SEARCH</c>) opens the first result whose target (Note,
    /// External, Task, Link, File…) or title matches, or the Ask row for
    /// <c>Ask</c>, through the click path.
    /// </summary>
    private string? _testSearchOpen = App.Automation ? Environment.GetEnvironmentVariable("ZERUS_TEST_SEARCH_OPEN") : null;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _testSearchOpenTimer;

    private void OpenTestSearchResult()
    {
        if (_testSearchOpen is not { Length: > 0 } wanted) return;
        var row = SearchResults.Items.OfType<ListViewItem>().FirstOrDefault(item =>
            (item.Tag is AskRow && string.Equals(wanted, "Ask", StringComparison.OrdinalIgnoreCase))
            || (item.Tag is SearchHit hit
                && (string.Equals(hit.Item.Target.ToString(), wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(hit.Item.Title, wanted, StringComparison.OrdinalIgnoreCase))));
        if (row is null) return;
        _testSearchOpen = null;
        // ZERUS_TEST_SEARCH_OPEN_DELAY=<seconds> opens the row later, so a test can change the vault first.
        if (double.TryParse(Environment.GetEnvironmentVariable("ZERUS_TEST_SEARCH_OPEN_DELAY"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var delay) && delay > 0)
        {
            // Kept in a field: an unreferenced timer can be collected before it fires.
            var timer = _testSearchOpenTimer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(delay);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => OpenSearchRow(row);
            timer.Start();
            return;
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => OpenSearchRow(row));
    }

    private void IndexExternalNotes()
    {
        _externalIndexing?.Cancel();
        _externalIndexing?.Dispose();
        var cancellation = _externalIndexing = new CancellationTokenSource();
        var store = new ExternalNotes(LinkUi.ExternalDirectory);
        _ = Task.Run(() =>
        {
            var records = new List<SearchExternalSource>();
            foreach (var entry in store.Entries())
            {
                cancellation.Token.ThrowIfCancellationRequested();
                records.Add(ExternalSearch.Read(store, entry));
            }
            return records;
        }, cancellation.Token).ContinueWith(task =>
        {
            if (cancellation.IsCancellationRequested) return;
            if (task.IsCompletedSuccessfully)
            {
                _search.ReplaceExternal(task.Result);
                DispatcherQueue.TryEnqueue(RunSearch);
            }
            else if (task.Exception is { } error)
            {
                App.Log(error);
            }
        }, TaskScheduler.Default);
    }

    /// <summary>Shows the External Notes view with the result's file open.</summary>
    private async Task ShowExternalHitAsync(string id)
    {
        if (!Guid.TryParse(id, out var entry)) return;
        if (FolderList.ItemsSource is BindableItems folders && folders.OfType<FolderItem>().FirstOrDefault(item => item.Kind == CollectionKind.External) is { } row)
        {
            FolderList.SelectedItem = row;
        }
        else
        {
            ShowSpecialView(CollectionKind.External);
        }
        if (SpecialHost.Content is ExternalNotesView view) await view.ShowAsync(entry);
    }
}
