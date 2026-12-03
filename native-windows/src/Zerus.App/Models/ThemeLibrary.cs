namespace Zerus.App.Models;

/// <summary>
/// Custom colours and saved themes (macOS <c>MacThemeSettingsView</c> /
/// <c>MacThemePreferences</c>): edit one role of the light or dark palette,
/// load a preset or saved theme (which also selects the matching
/// appearance), and save, replace or delete named palettes. Everything is
/// validated before it is stored; nothing is written into a vault.
/// </summary>
internal static class ThemeLibrary
{
    public sealed class ThemeException(string message) : Exception(message);

    private static AppSettings Settings => AppSettings.Current;

    /// <summary>The colours used when a role has no custom value: the
    /// Windows (Fluent) colours this app draws by default.</summary>
    public static Dictionary<string, string> Defaults(bool dark)
    {
        var accent = new Windows.UI.ViewManagement.UISettings().GetColorValue(dark ? Windows.UI.ViewManagement.UIColorType.AccentLight2 : Windows.UI.ViewManagement.UIColorType.AccentDark1);
        var link = new Windows.UI.ViewManagement.UISettings().GetColorValue(dark ? Windows.UI.ViewManagement.UIColorType.AccentLight3 : Windows.UI.ViewManagement.UIColorType.AccentDark2);
        return dark
            ? new() { ["accent"] = Hex(accent), ["link"] = Hex(link), ["text"] = "#FFFFFF", ["editorBg"] = "#282828", ["surface"] = "#202020", ["sidebarBg"] = "#1C1C1C", ["sidebarFg"] = "#E4E4E7" }
            : new() { ["accent"] = Hex(accent), ["link"] = Hex(link), ["text"] = "#1B1B1B", ["editorBg"] = "#FBFBFB", ["surface"] = "#F7F7F7", ["sidebarBg"] = "#F0F0F0", ["sidebarFg"] = "#262626" };
    }

    public static string Hex(Windows.UI.Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Dictionary<string, string>? Palette(bool dark) => dark ? Settings.DarkPalette : Settings.LightPalette;

    /// <summary>The palette as shown in the editor: custom values over the defaults.</summary>
    public static Dictionary<string, string> Effective(bool dark)
    {
        var result = Defaults(dark);
        foreach (var (role, value) in Palette(dark) ?? [])
        {
            if (ThemePresets.Hex(value) is { } hex) result[role] = hex;
        }
        return result;
    }

    /// <summary>Sets one role (#RGB or #RRGGBB) of the light or dark palette.</summary>
    public static void SetRole(bool dark, string role, string input)
    {
        var title = ThemePresets.Roles.FirstOrDefault(entry => entry.Role == role).Title ?? role;
        var hex = ThemePresets.Hex(input) ?? throw new ThemeException($"Enter #RGB or #RRGGBB for {title}.");
        var palette = new Dictionary<string, string>(Palette(dark) ?? Defaults(dark)) { [role] = hex };
        Store(dark, palette);
    }

    /// <summary>Back to the Windows colours for the light or dark palette.</summary>
    public static void Reset(bool dark) => Store(dark, null);

    /// <summary>Loads a preset or saved theme into the palette its background
    /// suits (light or dark), and selects that appearance, like macOS. Returns
    /// whether the dark palette was chosen.</summary>
    public static bool Load(Dictionary<string, string> chosen, bool currentlyDark)
    {
        var validated = Validated(chosen);
        var background = ThemePresets.Color(validated, "surface") ?? ThemePresets.Color(validated, "editorBg");
        var dark = currentlyDark;
        if (background is { } color)
        {
            dark = Luminance(color) < 0.5;
        }
        var palette = new Dictionary<string, string>(Palette(dark) ?? Defaults(dark));
        foreach (var (role, value) in validated) palette[role] = value;
        Store(dark, palette, apply: false);
        if (background is not null)
        {
            Settings.Appearance = dark ? "dark" : "light";
        }
        Settings.Apply();
        return dark;
    }

    /// <summary>sRGB relative luminance as macOS computes it (without linearising).</summary>
    public static double Luminance(Windows.UI.Color color) => (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255;

    public static IReadOnlyList<SavedTheme> Saved => Settings.SavedThemes ?? [];

    /// <summary>MacThemePreferences.checkedName: 1–80 characters, no control characters.</summary>
    public static string CheckedName(string value)
    {
        var name = value.Trim();
        if (name.Length == 0 || new System.Globalization.StringInfo(name).LengthInTextElements > 80 || name.Any(char.IsControl))
        {
            throw new ThemeException("Use a theme name of 1–80 characters without line breaks.");
        }
        return name;
    }

    public static bool Exists(string name) => Saved.Any(theme => string.Equals(theme.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the light or dark palette under a name; replaces a theme
    /// with the same name only when <paramref name="replacing"/>.</summary>
    public static void Save(string name, Dictionary<string, string> palette, bool replacing)
    {
        name = CheckedName(name);
        if (ThemePresets.All.Any(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ThemeException("Choose a name different from a built-in theme.");
        }
        var value = new SavedTheme { Name = name, Palette = Validated(palette) };
        var saved = new List<SavedTheme>(Saved);
        var index = saved.FindIndex(theme => string.Equals(theme.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            if (!replacing) throw new ThemeException("A theme with that name already exists. Choose another name.");
            saved[index] = value;
        }
        else
        {
            saved.Add(value);
        }
        Settings.SavedThemes = saved;
        Settings.Apply();
    }

    public static void Delete(string name)
    {
        var saved = Saved.Where(theme => !string.Equals(theme.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        Settings.SavedThemes = saved.Count == 0 ? null : saved;
        Settings.Apply();
    }

    /// <summary>Adds or replaces saved themes by name (desktop settings import).</summary>
    public static void Merge(IEnumerable<SavedTheme> themes)
    {
        var saved = new List<SavedTheme>(Saved);
        foreach (var theme in themes)
        {
            var index = saved.FindIndex(existing => string.Equals(existing.Name, theme.Name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) saved[index] = theme;
            else saved.Add(theme);
        }
        Settings.SavedThemes = saved.Count == 0 ? null : saved;
    }

    /// <summary>Every known role must hold a valid colour; other keys are kept.</summary>
    public static Dictionary<string, string> Validated(Dictionary<string, string> palette)
    {
        var result = new Dictionary<string, string>(palette);
        foreach (var (role, title) in ThemePresets.Roles)
        {
            if (!palette.TryGetValue(role, out var input)) continue;
            result[role] = ThemePresets.Hex(input) ?? throw new ThemeException($"Enter #RGB or #RRGGBB for {title}.");
        }
        return result;
    }

    private static void Store(bool dark, Dictionary<string, string>? palette, bool apply = true)
    {
        if (dark) Settings.DarkPalette = palette;
        else Settings.LightPalette = palette;
        if (apply) Settings.Apply();
    }
}
