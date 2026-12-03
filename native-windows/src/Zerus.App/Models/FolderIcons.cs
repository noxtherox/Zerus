using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace Zerus.App.Models;

/// <summary>
/// Folder icons as on macOS (MacFolderIcons): <c>.zerus/type-icons.json</c>
/// maps a folder path to <c>tabler:Name</c> (an icon from the bundled Tabler
/// catalogue, drawn in the text colour) or an emoji, changed with Change icon…
/// (Sidebar/IconPicker.cs, Zerus.Core.FolderIconSnapshot).
/// </summary>
internal static class FolderIcons
{
    private static Dictionary<string, string>? _catalog;
    private static readonly Dictionary<string, string> Recoloured = new(StringComparer.Ordinal);

    /// <summary>The vault's folder → icon value map (empty when missing or unreadable).</summary>
    public static Dictionary<string, string> Load(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var file = Path.Combine(root, ".zerus", "type-icons.json");
            if (!File.Exists(file)) return map;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    map[property.Name] = property.Value.GetString()!;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return map;
    }

    private static IReadOnlyDictionary<string, string>? _keywords;

    /// <summary>The catalogue's folder-name keywords for automatic icons
    /// (<c>MacFolderIconCatalog.suggestion</c>); empty when it can't be read,
    /// so nothing is suggested.</summary>
    public static IReadOnlyDictionary<string, string> Keywords()
    {
        if (_keywords is not null) return _keywords;
        try
        {
            return _keywords = Zerus.Core.FolderIconSuggestions.LoadKeywords(Path.Combine(AppContext.BaseDirectory, "Assets", "FolderIcons", "catalog.json"));
        }
        catch (Zerus.Core.NoteOperationException error)
        {
            App.Log(error);
            return _keywords = new Dictionary<string, string>();
        }
    }

    private static Dictionary<string, string> Catalog()
    {
        if (_catalog is not null) return _catalog;
        var catalog = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "FolderIcons", "catalog.json")));
            foreach (var icon in json.RootElement.GetProperty("icons").EnumerateArray())
            {
                if (icon.TryGetProperty("name", out var name) && icon.TryGetProperty("svg", out var svg))
                {
                    catalog[name.GetString()!] = svg.GetString()!;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            App.Log(error);
        }
        return _catalog = catalog;
    }

    /// <summary>The icon element for a sidebar row: the folder's icon, an
    /// emoji, or the Segoe glyph fallback.</summary>
    public static FrameworkElement Element(string? value, string fallbackGlyph, Windows.UI.Color foreground, double size = 16)
    {
        if (value is { Length: > 0 } && !value.StartsWith("tabler:", StringComparison.Ordinal) && value.Any(c => c > 127))
        {
            return new TextBlock { Text = value, FontSize = size * 0.8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        }
        if (value is not null && value.StartsWith("tabler:", StringComparison.Ordinal) && Catalog().TryGetValue(value[7..], out var svg))
        {
            var image = new Image { Width = size, Height = size };
            _ = SetSvgAsync(image, value, svg, foreground);
            return image;
        }
        return new FontIcon { Glyph = fallbackGlyph, FontSize = size * 0.875 };
    }

    private static async Task SetSvgAsync(Image image, string key, string svg, Windows.UI.Color foreground)
    {
        var colour = $"#{foreground.R:X2}{foreground.G:X2}{foreground.B:X2}";
        var cacheKey = key + colour;
        if (!Recoloured.TryGetValue(cacheKey, out var text))
        {
            text = svg.Replace("stroke=\"#000000\"", $"stroke=\"{colour}\"", StringComparison.Ordinal)
                .Replace("fill=\"#000000\"", $"fill=\"{colour}\"", StringComparison.Ordinal);
            Recoloured[cacheKey] = text;
        }
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text).AsBuffer());
            stream.Seek(0);
            var source = new SvgImageSource { RasterizePixelWidth = Math.Max(32, image.Width * 2), RasterizePixelHeight = Math.Max(32, image.Height * 2) };
            await source.SetSourceAsync(stream);
            image.Source = source;
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            App.Log(error);
        }
    }
}
