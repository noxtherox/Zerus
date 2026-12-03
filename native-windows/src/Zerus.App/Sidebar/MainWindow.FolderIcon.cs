using Microsoft.UI.Xaml;
using Zerus.App.Models;

namespace Zerus.App;

/// <summary>A folder's sidebar icon (type-icons.json, emoji or the folder
/// glyph) in the sidebar's colour, for folder pickers that mirror the sidebar
/// (MacNewNoteSheet's <c>MacFolderIcon</c>).</summary>
public sealed partial class MainWindow
{
    private FrameworkElement SidebarFolderIcon(string folder)
    {
        var dark = AppSettings.Current.Appearance switch { "dark" => true, "light" => false, _ => SystemIsDark() };
        var palette = dark ? AppSettings.Current.DarkPalette : AppSettings.Current.LightPalette;
        var foreground = ThemePresets.Color(palette, "sidebarFg") ?? (dark ? Windows.UI.Color.FromArgb(255, 0xE4, 0xE4, 0xE7) : Windows.UI.Color.FromArgb(255, 0x26, 0x26, 0x26));
        if (_library is { } library) _folderIcons ??= FolderIcons.Load(library.Root);
        return FolderIcons.Element(_folderIcons?.GetValueOrDefault(folder), FolderItem.FolderGlyph, foreground, 14);
    }
}
