using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Collections;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Collection header extras (MacWorkspaceView): Empty Trash in the Trash
/// header (<c>emptyTrashButton</c>, disabled while Trash is empty), Locations…
/// in Files (<c>filesView</c>) and Hide
/// subtype notes in the layout menu (<c>MacViewModeMenu</c>, folders only).
/// </summary>
public sealed partial class MainWindow
{
    private Button? _emptyTrashButton;
    private StackPanel? _listHeader;

    /// <summary>The list header's controls: Empty Trash, then the collection toolbar.
    /// One header panel is kept and only its toolbar swapped: re-parenting the
    /// button into a new panel can throw ("No installed components were
    /// detected"), which fail-fasts the app from the startup reconcile.</summary>
    private StackPanel ListHeader(CollectionToolbar toolbar)
    {
        if (_listHeader is null)
        {
            _emptyTrashButton = NewEmptyTrashButton();
            _listHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            _listHeader.Children.Add(_emptyTrashButton);
            _listHeader.Children.Add(FileLocationsButton());
        }
        while (_listHeader.Children.Count > 2) _listHeader.Children.RemoveAt(2);
        _listHeader.Children.Add(toolbar);
        return _listHeader;
    }

    private Button NewEmptyTrashButton()
    {
        var button = new Button
        {
            Content = "Empty Trash",
            Padding = new Thickness(8, 3, 8, 4),
            Foreground = global::Zerus.App.Editor.BlockRow.Brush("AccentTextFillColorPrimaryBrush"),
            IsEnabled = HasTrashedNotes(),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Empty Trash");
        ToolTipService.SetToolTip(button, "Permanently delete every note in Trash");
        button.Click += async (_, _) => await PurgeNotesAsync(null);
        return button;
    }

    private bool HasTrashedNotes() => _library?.HasTrashed == true;

    /// <summary>Shows Empty Trash only for Trash, enabled while it has notes,
    /// and Locations… only for Files (MacWorkspaceView <c>filesView</c>).</summary>
    private void UpdateEmptyTrash(FolderItem? item)
    {
        FileLocationsButton().Visibility = item?.Kind == CollectionKind.Files ? Visibility.Visible : Visibility.Collapsed;
        if (_emptyTrashButton is not { } button) return;
        button.Visibility = item?.Kind == CollectionKind.Trash ? Visibility.Visible : Visibility.Collapsed;
        button.IsEnabled = HasTrashedNotes();
    }

    private bool SubtypesHiddenFor(string folder) => _sidebarState?.HideSubtypes.Contains(folder) == true;

    /// <summary>Hide subtype notes from the layout menu: saved with the
    /// sidebar preferences and applied to the open collection at once.</summary>
    private void HideSubtypesFor(string folder, bool hide)
    {
        SetHideSubtypes(folder, hide);
        if (_library is { } library && _sidebarState is { } state)
        {
            library.HideSubtypes = state.HideSubtypes.ToHashSet(StringComparer.Ordinal);
        }
        CollectionChanged();
    }
}
