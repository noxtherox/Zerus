using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Search Everything's "Refresh search index" (macOS MacSearchView footer):
/// re-reads the vault from disk and rebuilds the whole index, including file
/// contents; the status says how many files have searchable content.
/// </summary>
public sealed partial class MainWindow
{
    private Button? _searchRefresh;
    private TextBlock? _searchIndexStatus;

    private void EnsureSearchRefresh()
    {
        if (_searchRefresh is not null) return;
        _searchIndexStatus = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_searchIndexStatus, "Search index status");
        _searchRefresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(7) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_searchRefresh, "Refresh search index");
        ToolTipService.SetToolTip(_searchRefresh, "Refresh search index");
        _searchRefresh.Click += async (_, _) => await RefreshSearchIndexAsync();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(_searchIndexStatus);
        footer.Children.Add(_searchRefresh);
        Grid.SetRow(footer, 2);
        Grid.SetColumn(footer, 1);
        SearchPanel.Children.Add(footer);
        if (_pendingIndexStatus is { } pending) ShowSearchIndexStatus(pending.Text, pending.Tip);
    }

    private (string Text, string? Tip)? _pendingIndexStatus;

    private void ShowSearchIndexStatus(string text, string? tip)
    {
        _pendingIndexStatus = (text, tip);
        if (_searchIndexStatus is null) return;
        _searchIndexStatus.Text = text;
        ToolTipService.SetToolTip(_searchIndexStatus, tip ?? text);
    }

    private void ReportFileIndex(List<SearchFileSource> files)
    {
        var indexed = files.Count(file => file.Issue is null);
        var nameOnly = files.Count - indexed;
        var text = $"Content indexed in {indexed} {(indexed == 1 ? "file" : "files")} · {nameOnly} filename only.";
        ShowSearchIndexStatus(text, text + " Refresh to check file changes.");
    }

    private async Task RefreshSearchIndexAsync()
    {
        if (_library is null || _searchRefresh is null) return;
        _searchRefresh.IsEnabled = false;
        try
        {
            await ReloadLibraryAsync((NoteList.SelectedItem as NoteItem)?.Note.Path, null);
            _searchIndexStale = true;
            if (SearchOverlay.Visibility == Visibility.Visible) OpenSearch();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Zerus.Core.VaultException)
        {
            ShowSearchIndexStatus("Couldn't refresh: " + error.Message, null);
        }
        finally
        {
            _searchRefresh.IsEnabled = true;
        }
    }
}
