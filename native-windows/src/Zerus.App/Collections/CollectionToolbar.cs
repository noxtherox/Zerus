using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.Core;
using Zerus.Core.Collections;

namespace Zerus.App.Collections;

/// <summary>
/// Collection controls shared by the note list header and the collection
/// views: the layout menu (<c>MacViewModeMenu</c>), the
/// Sort &amp; filter button with its active-filter count, and the saved views
/// menu (<c>MacSavedViewsMenu</c>, folders only).
/// </summary>
internal sealed partial class CollectionToolbar : StackPanel
{
    private readonly CollectionController _controller;
    private readonly Func<IReadOnlyList<ScannedNote>> _scope;
    private readonly bool _compact;

    /// <param name="scope">The collection's notes before filters, for the filter choices.</param>
    /// <param name="compact">Icon buttons for the narrow note list header.</param>
    public CollectionToolbar(CollectionController controller, Func<IReadOnlyList<ScannedNote>> scope, bool compact)
    {
        _controller = controller;
        _scope = scope;
        _compact = compact;
        Orientation = Orientation.Horizontal;
        Spacing = compact ? 2 : 8;
        Rebuild();
    }

    public void Rebuild()
    {
        Children.Clear();
        // Every note collection has layouts; smart ones keep theirs on this PC.
        Children.Add(ModeButton());
        Children.Add(FilterButton());
        if (_controller.IsFolder)
        {
            Children.Add(ViewsButton());
        }
    }

    private static Brush Transparent => new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private Button Styled(Button button, string name, string tip)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, tip);
        if (_compact)
        {
            button.Padding = new Thickness(7, 4, 7, 4);
            button.Background = Transparent;
            button.BorderThickness = new Thickness(0);
        }
        return button;
    }

    private static StackPanel Label(string glyph, string? text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
        if (text is not null) panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private Button ModeButton()
    {
        var menu = new MenuFlyout();
        foreach (var mode in CollectionController.Modes)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = CollectionController.ModeLabel(mode),
                Icon = new FontIcon { Glyph = CollectionController.ModeGlyph(mode) },
                IsChecked = mode == _controller.Mode,
                GroupName = "mode",
            };
            item.Click += (_, _) => ModeChosen?.Invoke(this, mode);
            menu.Items.Add(item);
        }
        // MacViewModeMenu: a folder collection can hide notes from its subfolders.
        if (_controller.IsFolder && _controller.Folder is { } folder && SubtypesHidden is not null && HideSubtypes is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var subtypes = new ToggleMenuFlyoutItem { Text = "Hide subtype notes" };
            menu.Opening += (_, _) => subtypes.IsChecked = SubtypesHidden?.Invoke(folder) == true;
            subtypes.Click += (_, _) => HideSubtypes?.Invoke(folder, subtypes.IsChecked);
            menu.Items.Add(subtypes);
        }
        var label = CollectionController.ModeLabel(_controller.Mode);
        return Styled(new DropDownButton { Content = Label(CollectionController.ModeGlyph(_controller.Mode), _compact ? null : label), Flyout = menu },
            "Layout: " + label, "Change layout");
    }

    /// <summary>Whether a folder hides its subtype notes (set by the window,
    /// before <see cref="Rebuild"/>).</summary>
    public Func<string, bool>? SubtypesHidden { get; set; }

    /// <summary>Hide subtype notes was toggled for a folder.</summary>
    public Action<string, bool>? HideSubtypes { get; set; }

    /// <summary>A layout was chosen from the menu (even the current one, which
    /// returns from an open note to the collection view).</summary>
    public event EventHandler<ViewMode>? ModeChosen;

    private Button FilterButton()
    {
        var count = _controller.Filters.ActiveCount(CollectionController.Preferred);
        var text = count == 0 ? "Filter" : string.Create(CultureInfo.CurrentCulture, $"Filter ({count})");
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) => flyout.Content = new FilterPanel(_controller, _scope);
        var button = Styled(new Button { Content = Label("", _compact ? (count == 0 ? null : count.ToString(CultureInfo.CurrentCulture)) : text), Flyout = flyout },
            "Sort and filter" + (count == 0 ? string.Empty : string.Create(CultureInfo.CurrentCulture, $", {count} active")), "Sort & filter");
        if (count > 0 && _compact)
        {
            button.Foreground = Editor.BlockRow.Brush("AccentTextFillColorPrimaryBrush");
        }
        if (_controller.Draft)
        {
            ToolTipService.SetToolTip(button, "Sort & filter – finish the property filter to share it with this folder");
        }
        return button;
    }

    private Button ViewsButton()
    {
        var menu = new MenuFlyout();
        foreach (var entry in _controller.SavedViews)
        {
            var item = new MenuFlyoutItem { Text = entry.Name };
            item.Click += (_, _) => _controller.ApplyView(entry);
            menu.Items.Add(item);
        }
        if (_controller.SavedViews.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        var save = new MenuFlyoutItem { Text = "Save current view…" };
        save.Click += async (_, _) => await SaveAsync();
        menu.Items.Add(save);
        if (_controller.SavedViews.Count > 0)
        {
            var rename = new MenuFlyoutSubItem { Text = "Rename" };
            var delete = new MenuFlyoutSubItem { Text = "Delete" };
            foreach (var entry in _controller.SavedViews)
            {
                var renameItem = new MenuFlyoutItem { Text = entry.Name };
                renameItem.Click += async (_, _) => await RenameAsync(entry);
                rename.Items.Add(renameItem);
                var deleteItem = new MenuFlyoutItem { Text = entry.Name };
                deleteItem.Click += async (_, _) => await DeleteAsync(entry);
                delete.Items.Add(deleteItem);
            }
            menu.Items.Add(rename);
            menu.Items.Add(delete);
        }
        return Styled(new DropDownButton { Content = Label("", _compact ? null : "Views"), Flyout = menu },
            "Saved views", "Saved views");
    }

    private async Task SaveAsync()
    {
        var name = new TextBox { PlaceholderText = "View name" };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Text = string.Empty };
        name.TextChanged += (_, _) => note.Text = _controller.SavedViews.Any(entry => string.Equals(entry.Name, name.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            ? "Saving replaces the existing view with this name." : string.Empty;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(name);
        panel.Children.Add(note);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Save current view",
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && _controller.SaveView(name.Text))
        {
            Rebuild();
        }
    }

    private async Task RenameAsync(SavedView entry)
    {
        var name = new TextBox { Text = entry.Name };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Rename saved view",
            Content = name,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && _controller.RenameView(entry, name.Text))
        {
            Rebuild();
        }
    }

    private async Task DeleteAsync(SavedView entry)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete “{entry.Name}”?",
            Content = "The folder's current view is not changed.",
            PrimaryButtonText = "Delete saved view",
            CloseButtonText = "Cancel",
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && _controller.DeleteView(entry))
        {
            Rebuild();
        }
    }
}
