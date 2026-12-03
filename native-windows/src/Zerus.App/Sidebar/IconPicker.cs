using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Zerus.App.Models;

namespace Zerus.App.Sidebar;

/// <summary>The offline Tabler catalogue for the icon pickers (macOS
/// <c>MacFolderIconCatalog</c>): entries in catalogue order and word search.</summary>
internal static class IconCatalog
{
    internal sealed record Entry(string Name, string Label, string SearchText);

    private static List<Entry>? _entries;

    public static string? Issue { get; private set; }

    public static IReadOnlyList<Entry> Entries
    {
        get
        {
            if (_entries is not null) return _entries;
            var entries = new List<Entry>();
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "FolderIcons", "catalog.json")));
                foreach (var icon in json.RootElement.GetProperty("icons").EnumerateArray())
                {
                    var name = icon.GetProperty("name").GetString()!;
                    entries.Add(new Entry(name, icon.TryGetProperty("label", out var label) ? label.GetString() ?? name : name,
                        icon.TryGetProperty("searchText", out var search) ? search.GetString() ?? name.ToLowerInvariant() : name.ToLowerInvariant()));
                }
                Issue = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                App.Log(error);
                Issue = "The offline icon catalog is missing. Reinstall the app to restore it.";
            }
            return _entries = entries;
        }
    }

    /// <summary>Entries whose search text contains every word of <paramref name="query"/>.</summary>
    public static List<Entry> Matches(string query)
    {
        var words = new string(query.ToLowerInvariant().Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? [.. Entries] : Entries.Where(entry => words.All(word => entry.SearchText.Contains(word, StringComparison.Ordinal))).ToList();
    }
}

/// <summary>A searchable grid of catalogue icons, 160 at a time ("Show more").</summary>
internal sealed class IconGrid
{
    private readonly VariableSizedWrapGrid _grid = new() { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 10, ItemWidth = 44, ItemHeight = 44 };
    private readonly StackPanel _panel = new() { Spacing = 8 };
    private readonly Button _more = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _empty = new() { Opacity = 0.7, Margin = new Thickness(8) };
    private readonly Func<string?> _selected;
    private readonly Action<string> _choose;
    private readonly Windows.UI.Color _foreground;
    private List<IconCatalog.Entry> _matches = [];
    private int _count = 160;

    public IconGrid(Func<string?> selected, Action<string> choose, Windows.UI.Color foreground)
    {
        (_selected, _choose, _foreground) = (selected, choose, foreground);
        _panel.Children.Add(_grid);
        _panel.Children.Add(_more);
        _panel.Children.Add(_empty);
        _more.Click += (_, _) =>
        {
            _count += 160;
            Render();
        };
        View = new ScrollViewer { Content = _panel, Height = 280 };
    }

    public FrameworkElement View { get; }

    public int MatchCount => _matches.Count;

    public void Search(string query)
    {
        _matches = IconCatalog.Matches(query);
        _count = 160;
        Render();
    }

    public void Render()
    {
        _grid.Children.Clear();
        var selected = _selected();
        foreach (var entry in _matches.Take(_count))
        {
            var value = "tabler:" + entry.Name;
            var button = new Button
            {
                Content = FolderIcons.Element(value, FolderItem.FolderGlyph, _foreground, 22),
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                Background = value == selected ? global::Zerus.App.Editor.BlockRow.Brush("AccentFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(button, entry.Label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Use " + entry.Label + " icon");
            button.Click += (_, _) => _choose(value);
            _grid.Children.Add(button);
        }
        var remaining = _matches.Count - _count;
        _more.Content = string.Create(CultureInfo.CurrentCulture, $"Show more ({remaining} remaining)");
        _more.Visibility = remaining > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = IconCatalog.Issue ?? "No matching icons";
        _empty.Visibility = _matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>Vault tiles (macOS <c>MacVaultIconView</c>): the vault's image,
/// an emoji, a catalogue icon or letters on a coloured rounded square.</summary>
internal static class VaultIcon
{
    public static FrameworkElement Create(string path, string? value, double size)
    {
        var tile = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(tile, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var tint = new SolidColorBrush(RecentVaults.Tint(path));
        if (value is not null && value.StartsWith("image:", StringComparison.Ordinal) && RecentVaults.ImageFolder is { } folder
            && Path.Combine(folder, value[6..]) is var file && File.Exists(file))
        {
            tile.Background = new ImageBrush { ImageSource = new BitmapImage(new Uri(file)) { DecodePixelWidth = (int)(size * 2) }, Stretch = Stretch.UniformToFill };
        }
        else if (value is not null && value.StartsWith("emoji:", StringComparison.Ordinal))
        {
            tile.Background = global::Zerus.App.Editor.BlockRow.Brush("SubtleFillColorSecondaryBrush");
            tile.Child = new TextBlock { Text = value[6..], FontSize = size * 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        else if (value is not null && value.StartsWith("tabler:", StringComparison.Ordinal))
        {
            tile.Background = tint;
            var icon = FolderIcons.Element(value, FolderItem.FolderGlyph, Microsoft.UI.Colors.White, size * 0.58);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            tile.Child = icon;
        }
        else
        {
            tile.Background = tint;
            var letters = value is not null && value.StartsWith("letter:", StringComparison.Ordinal) ? value[7..] : RecentVaults.Letter(path);
            tile.Child = new TextBlock
            {
                Text = letters,
                FontSize = size * (letters.Length > 1 ? 0.4 : 0.5),
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return tile;
    }
}
