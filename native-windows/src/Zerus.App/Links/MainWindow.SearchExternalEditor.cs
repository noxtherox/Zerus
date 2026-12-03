using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// An External notes result opens over the Search Everything panel
/// (MacSearchView <c>openedExternal</c> → MacExternalEditor sheet): a
/// standalone <see cref="ExternalNotesView"/> with the same saving, recovery
/// drafts, conflict handling and 8-second re-read as the External Notes
/// view. A file already open in another editor (the External Notes view of
/// any window) is focused there instead. Done saves (or keeps the recovery
/// draft) and returns to the search results.
/// </summary>
public sealed partial class MainWindow
{
    private Grid? _searchExternalHost;
    private ExternalNotesView? _searchExternal;

    /// <summary>The search editor while it is shown.</summary>
    private ExternalNotesView? ShownSearchExternal =>
        _searchExternalHost?.Visibility == Visibility.Visible ? _searchExternal : null;

    /// <summary>Every external editor of this window (close, CLI setup checks).</summary>
    private IEnumerable<ExternalNotesView> ExternalEditors()
    {
        foreach (var view in _specialViews.Values.OfType<ExternalNotesView>()) yield return view;
        if (_searchExternal is { } search) yield return search;
    }

    private ExternalNotesView EnsureSearchExternal()
    {
        if (_searchExternal is { } existing) return existing;
        var view = _searchExternal = new ExternalNotesView(AppWindow.Id, () => _library?.Root, () => _library?.FolderPaths() ?? [], OpenVaultNoteFromSearchExternal, LinkVaultChanged, standalone: true)
        {
            OpenVault = OpenRecentVaultAsync,
        };
        view.FocusRequested = () =>
        {
            Activate();
            if (_searchExternalHost is { } shown) shown.Visibility = Visibility.Visible;
        };
        view.DoneRequested += async (_, _) => await CloseSearchExternalAsync();
        view.FollowLink = async (target, isWiki, editor) =>
            await FollowLinkAsync(target, isWiki, editor, _session?.RelativePath, _session?.Document.Serialize());
        var panel = new Border
        {
            MaxWidth = 1100,
            Margin = new Thickness(40, 24, 40, 40),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush"),
            Background = LinkUi.Brush("SolidBackgroundFillColorBaseBrush"),
            Child = view,
        };
        var host = _searchExternalHost = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)),
            Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(host, "External note over search");
        host.Children.Add(panel);
        Grid.SetRow(host, 1);
        if (SearchOverlay.Parent is Panel root) root.Children.Insert(root.Children.IndexOf(SearchOverlay) + 1, host);
        return view;
    }

    /// <summary>Opens an External notes search result (MacSearchView.open's <c>.external</c> case).</summary>
    private async Task ShowExternalHitAsync(string id)
    {
        if (!Guid.TryParse(id, out var entry)) return;
        // Already open in an External Notes view (this window or another): focus it.
        if (ExternalEditorClaims.Owner(entry) is { } owner && !ReferenceEquals(owner, _searchExternal))
        {
            owner.FocusRequested?.Invoke();
            return;
        }
        var view = EnsureSearchExternal();
        _searchExternalHost!.Visibility = Visibility.Visible;
        if (!await view.ShowAsync(entry))
        {
            _searchExternalHost.Visibility = Visibility.Collapsed;
            ShowStatus(InfoBarSeverity.Warning, "External note unavailable", "This external connection changed. Refresh search.");
        }
    }

    /// <summary>Done: saves or keeps the draft, then returns to the results.
    /// False (with the reason shown) keeps the editor open.</summary>
    private async Task<bool> CloseSearchExternalAsync()
    {
        if (_searchExternal is not { } view || _searchExternalHost is not { } host) return true;
        if (await view.FinishAsync() is { } refusal)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't close the external note", refusal);
            if (view.OpenSession is not null) return false;
        }
        host.Visibility = Visibility.Collapsed;
        // The External Notes list re-reads its rows (MacSearchView onDismiss refresh).
        foreach (var external in _specialViews.Values.OfType<ExternalNotesView>()) external.Reload();
        if (SearchOverlay.Visibility == Visibility.Visible) RunSearch();
        return true;
    }

    /// <summary>A vault note opened from the search editor (a moved or
    /// copied file's vault copy): the editor and search close first.</summary>
    private async void OpenVaultNoteFromSearchExternal(string path)
    {
        if (!await CloseSearchExternalAsync()) return;
        CloseSearch();
        OpenVaultNoteFromView(path);
    }

    /// <summary>A note link followed from the search editor leaves it (and
    /// search) for the note; false when the editor couldn't close.</summary>
    private async Task<bool> LeaveSearchExternalForNoteAsync(NoteEditor source)
    {
        if (_searchExternal is not { } view || !ReferenceEquals(view.EditorControl, source)) return true;
        if (!await CloseSearchExternalAsync()) return false;
        CloseSearch();
        return true;
    }

    /// <summary>The External Notes view focuses itself: this window comes
    /// forward, search closes unless its editor has the file, and the
    /// External Notes row is selected.</summary>
    private void WireExternalFocus(ExternalNotesView view)
    {
        view.FocusRequested = () =>
        {
            Activate();
            if (ShownSearchExternal is null && SearchOverlay.Visibility == Visibility.Visible) CloseSearch();
            if (FolderList.ItemsSource is BindableItems folders && folders.OfType<FolderItem>().FirstOrDefault(item => item.Kind == CollectionKind.External) is { } row)
            {
                FolderList.SelectedItem = row;
            }
            else
            {
                ShowSpecialView(CollectionKind.External);
            }
        };
    }
}
