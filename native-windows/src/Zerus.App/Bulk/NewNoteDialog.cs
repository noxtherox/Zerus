using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;

namespace Zerus.App.Bulk;

/// <summary>
/// New note… (macOS MacNewNoteSheet): a title (Untitled when empty) and
/// the destination folder from a collapsible folder tree, preselecting the
/// browsed folder or the vault's default folder.
/// </summary>
internal static class NewNoteDialog
{
    private const string RootLabel = "Vault root";

    /// <summary>Returns (title, folder) or null when cancelled.</summary>
    public static async Task<(string Title, string Folder)?> ShowAsync(XamlRoot xamlRoot, IReadOnlyList<string> folders, string current, string defaultFolder)
    {
        // Every destination plus its ancestors.
        var all = new SortedSet<string>(folders, StringComparer.CurrentCultureIgnoreCase) { defaultFolder, current };
        foreach (var path in all.ToList())
        {
            var parts = path.Split('/');
            for (var count = 1; count < parts.Length; count++) all.Add(string.Join('/', parts.Take(count)));
        }
        all.Remove(string.Empty);
        var tree = all.ToList();
        var collapsed = new HashSet<string>(StringComparer.Ordinal);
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

        void Render()
        {
            var rows = new List<ListViewItem>();
            var rootRow = new ListViewItem { Content = Label(string.Empty, RootLabel, false), Tag = string.Empty };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rootRow, RootLabel);
            rows.Add(rootRow);
            foreach (var path in tree.Where(path => !collapsed.Any(folder => path.StartsWith(folder + "/", StringComparison.Ordinal))))
            {
                var row = new ListViewItem { Content = Label(path, path[(path.LastIndexOf('/') + 1)..], HasChildren(path)), Tag = path };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, path);
                rows.Add(row);
            }
            list.Items.Clear();
            foreach (var row in rows) list.Items.Add(row);
            list.SelectedItem = rows.FirstOrDefault(row => (string)row.Tag == selected) ?? rows[0];
            location.Text = selected.Length == 0 ? RootLabel : selected.Replace("/", " › ", StringComparison.Ordinal);
        }

        FrameworkElement Label(string path, string name, bool expandable)
        {
            var grid = new Grid { ColumnSpacing = 6, Padding = new Thickness(path.Count(c => c == '/') * 14, 0, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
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
                chevron.Click += (_, _) =>
                {
                    if (!collapsed.Remove(path))
                    {
                        collapsed.Add(path);
                        if (selected.StartsWith(path + "/", StringComparison.Ordinal)) selected = path;
                    }
                    Render();
                };
                grid.Children.Add(chevron);
            }
            var text = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            if (path == defaultFolder)
            {
                var badge = BulkUi.Caption("Default", 0.55);
                badge.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(badge, 2);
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
