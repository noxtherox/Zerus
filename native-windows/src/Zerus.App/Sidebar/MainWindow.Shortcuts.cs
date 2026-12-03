using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>
/// The External Notes sidebar row (macOS <c>MacSidebarItem.navigation</c>):
/// like Tasks, it shows a view of its own in <c>SpecialHost</c> instead of
/// the note list and editor. Links and Files are note collections.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<CollectionKind, FrameworkElement> _specialViews = [];
    private string? _specialRoot;

    /// <summary>Shows the External Notes view for <paramref name="kind"/>, or
    /// hides the special view when null.</summary>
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
            // A dropped view saves its open file (or keeps its draft) and releases it.
            foreach (var external in _specialViews.Values.OfType<Links.ExternalNotesView>()) Links.LinkUi.Fire(external.CloseAsync());
            _specialViews.Clear();
            _specialRoot = library.Root;
        }
        if (!_specialViews.TryGetValue(shown, out var view))
        {
            view = CreateExternalView();
            _specialViews[shown] = view;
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
