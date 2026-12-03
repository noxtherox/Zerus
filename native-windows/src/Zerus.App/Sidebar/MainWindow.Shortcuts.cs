using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// The Links, Files and External Notes sidebar rows (macOS
/// <c>MacSidebarItem.navigation</c>): like Tasks, each shows a view of its
/// own in <c>SpecialHost</c> instead of the note list and editor.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<CollectionKind, FrameworkElement> _specialViews = [];
    private string? _specialRoot;

    /// <summary>Shows the view for <paramref name="kind"/> (Links, Files or
    /// External), or hides the special view when null.</summary>
    private void ShowSpecialView(CollectionKind? kind)
    {
        if (kind is not { } shown || _library is not { } library)
        {
            if (SpecialHost.Visibility == Visibility.Visible)
            {
                SpecialHost.Visibility = Visibility.Collapsed;
                SpecialHost.Content = null;
            }
            return;
        }
        if (_specialRoot != library.Root)
        {
            _specialViews.Clear();
            _specialRoot = library.Root;
        }
        if (!_specialViews.TryGetValue(shown, out var view))
        {
            view = CreateLinkView(shown, library);
            _specialViews[shown] = view;
            // Image changes in a Links/Files note pane keep the window busy (MainWindow.WindowClose).
            if (view switch { Links.LinksView links => links.NotePane, Links.FilesView files => files.NotePane, _ => null } is { } pane) pane.Editor.BeginBusy = BeginBusy;
        }
        SpecialHost.Content = view;
        SpecialHost.Visibility = Visibility.Visible;
        TasksHost.Visibility = Visibility.Collapsed;
        CollectionHost.Visibility = Visibility.Collapsed;
        ListPane.Visibility = Visibility.Collapsed;
        EditorPane.Visibility = Visibility.Collapsed;
        InspectorPane.Visibility = Visibility.Collapsed;
    }
}
