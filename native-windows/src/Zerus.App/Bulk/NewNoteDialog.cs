using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App.Bulk;

/// <summary>
/// New note… (macOS MacNewNoteSheet): a title (Untitled when empty) and
/// the destination folder from a collapsible folder tree in the sidebar's
/// order, with its icons, mirroring its collapsed folders (the preselected
/// folder always shown), preselecting the browsed folder or the vault's
/// default folder. ↑/↓ in the title field or the tree move the choice, ←/→
/// in the tree collapse (or go to the parent) and expand.
/// </summary>
internal static class NewNoteDialog
{
    private const string RootLabel = "Vault root";

    /// <summary>Returns (title, folder) or null when cancelled.</summary>
    /// <param name="order">This PC's sidebar folder order (MacFolderOrdering preference).</param>
    /// <param name="sidebarCollapsed">The sidebar's collapsed folders, mirrored.</param>
    /// <param name="icon">The sidebar icon for a folder.</param>
    public static async Task<(string Title, string Folder)?> ShowAsync(XamlRoot xamlRoot, IReadOnlyList<string> folders, string current, string defaultFolder,
        IReadOnlyList<string>? order = null, IReadOnlyCollection<string>? sidebarCollapsed = null, Func<string, FrameworkElement>? icon = null)
    {
        // Every destination plus its ancestors, in the sidebar's order.
        var all = new HashSet<string>(folders, StringComparer.Ordinal) { defaultFolder, current };
        foreach (var path in all.ToList())
        {
            var parts = path.Split('/');
            for (var count = 1; count < parts.Length; count++) all.Add(string.Join('/', parts.Take(count)));
        }
        all.Remove(string.Empty);
        var tree = new Zerus.Core.FolderOrdering(all, order ?? []).Ordered;
        // The sidebar's collapsed folders, except those hiding the preselected one.
        var collapsed = new HashSet<string>((sidebarCollapsed ?? []).Where(folder => !current.StartsWith(folder + "/", StringComparison.Ordinal)), StringComparer.Ordinal);
        var selected = current;

        var title = new TextBox { Header = "Title", PlaceholderText = "Untitled", MinWidth = 400 };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 280, BorderThickness = new Thickness(1), BorderBrush = BulkUi.Brush("CardStrokeColorDefaultBrush") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Folder");
        var location = BulkUi.Caption(string.Empty);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "New note",
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = BulkUi.Theme,
        };

        bool HasChildren(string path) => tree.Any(item => item.StartsWith(path + "/", StringComparison.Ordinal));

        List<string> Visible() => [string.Empty, .. tree.Where(path => !collapsed.Any(folder => path.StartsWith(folder + "/", StringComparison.Ordinal)))];

        void Select(string path)
        {
            selected = path;
            if (list.Items.OfType<ListViewItem>().FirstOrDefault(row => (string)row.Tag == path) is { } row)
            {
                list.SelectedItem = row;
                list.ScrollIntoView(row);
            }
        }

        void Move(int step)
        {
            var rows = Visible();
            var index = rows.IndexOf(selected);
            if (index < 0) index = step > 0 ? -1 : rows.Count;
            Select(rows[Math.Clamp(index + step, 0, rows.Count - 1)]);
        }

        void SetCollapsed(string path, bool value)
        {
            if (!HasChildren(path)) return;
            if (value)
            {
                collapsed.Add(path);
                if (selected.StartsWith(path + "/", StringComparison.Ordinal)) selected = path;
            }
            else
            {
                collapsed.Remove(path);
            }
            Render();
        }

        void Render()
        {
            var rows = new List<ListViewItem>();
            var rootRow = new ListViewItem { Content = Label(string.Empty, RootLabel, false), Tag = string.Empty };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rootRow, RootLabel);
            rows.Add(rootRow);
            foreach (var path in Visible().Skip(1))
            {
                var row = new ListViewItem { Content = Label(path, path[(path.LastIndexOf('/') + 1)..], HasChildren(path)), Tag = path };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, path);
                rows.Add(row);
            }
            list.Items.Clear();
            foreach (var row in rows) list.Items.Add(row);
            var chosen = rows.FirstOrDefault(row => (string)row.Tag == selected) ?? rows[0];
            list.SelectedItem = chosen;
            list.ScrollIntoView(chosen);
            location.Text = selected.Length == 0 ? RootLabel : selected.Replace("/", " › ", StringComparison.Ordinal);
        }

        FrameworkElement Label(string path, string name, bool expandable)
        {
            var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(path.Count(c => c == '/') * 14, 0, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (expandable)
            {
                var chevron = new Button
                {
                    Content = new FontIcon { Glyph = collapsed.Contains(path) ? "" : "", FontSize = 9 },
                    Padding = new Thickness(0),
                    MinWidth = 0,
                    Width = 18,
                    Height = 20,
                    Background = BulkUi.Brush("SubtleFillColorTransparentBrush"),
                    BorderThickness = new Thickness(0),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chevron, (collapsed.Contains(path) ? "Expand " : "Collapse ") + path);
                chevron.Click += (_, _) => SetCollapsed(path, !collapsed.Contains(path));
                grid.Children.Add(chevron);
            }
            var glyph = path.Length == 0 ? new FontIcon { Glyph = "\uE80F", FontSize = 14 } : icon?.Invoke(path) ?? new FontIcon { Glyph = "\uE8B7", FontSize = 14 };
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyph.Opacity = 0.75;
            Grid.SetColumn(glyph, 1);
            grid.Children.Add(glyph);
            var text = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(text, 2);
            grid.Children.Add(text);
            if (path == defaultFolder)
            {
                var badge = BulkUi.Caption("Default", 0.55);
                badge.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(badge, 3);
                grid.Children.Add(badge);
            }
            return grid;
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListViewItem { Tag: string path })
            {
                selected = path;
                location.Text = path.Length == 0 ? RootLabel : path.Replace("/", " › ", StringComparison.Ordinal);
            }
        };
        list.DoubleTapped += (_, _) => dialog.Hide();
        // ↑/↓ from the title field move the folder choice (MacNewNoteSheet onKeyPress).
        title.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)) return;
            e.Handled = true;
            Move(e.Key == Windows.System.VirtualKey.Down ? 1 : -1);
        };
        // ←/→ in the tree collapse (or go to the parent) and expand.
        list.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Right:
                    e.Handled = true;
                    SetCollapsed(selected, false);
                    break;
                case Windows.System.VirtualKey.Left:
                    e.Handled = true;
                    if (HasChildren(selected) && !collapsed.Contains(selected)) SetCollapsed(selected, true);
                    else if (selected.Length > 0) Select(selected.Contains('/', StringComparison.Ordinal) ? selected[..selected.LastIndexOf('/')] : string.Empty);
                    break;
                default:
                    return;
            }
            if (list.ContainerFromItem(list.SelectedItem) is ListViewItem focused) focused.Focus(FocusState.Keyboard);
        };
        Render();

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(title);
        panel.Children.Add(BulkUi.Heading("Folder"));
        panel.Children.Add(list);
        panel.Children.Add(location);
        dialog.Content = panel;
        var doubleTapped = false;
        list.DoubleTapped += (_, _) => doubleTapped = true;
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary && !doubleTapped)
        {
            return null;
        }
        var name = title.Text.Trim();
        return (name.Length == 0 ? Zerus.Core.NoteOperations.DefaultTitle : name, selected);
    }
}
