namespace Zerus.App.Models;

/// <summary>The palette roles and named presets of the macOS app
/// (<c>MacThemePresets.swift</c>), so a theme looks the same on both.</summary>
internal static class ThemePresets
{
    public static readonly (string Role, string Title)[] Roles =
    [
        ("accent", "Accent"),
        ("link", "Links"),
        ("text", "Editor and list text"),
        ("editorBg", "Editor background"),
        ("surface", "List background"),
        ("sidebarBg", "Sidebar background"),
        ("sidebarFg", "Sidebar text"),
    ];

    public static readonly (string Name, Dictionary<string, string> Palette)[] All =
    [
        ("Zerus", P("#D84B40", "#0B6ACD", "#020817", "#FFFFFF", "#F9F8F6", "#1F1F23", "#E4E4E7")),
        ("Ember", P("#C2410C", "#B45309", "#292018", "#FFFCF7", "#F8F1E7", "#2C1C12", "#F0E4D7")),
        ("Forest", P("#2F9E63", "#0F766E", "#122117", "#FDFFFC", "#F1F6F0", "#14231A", "#D7E8DC")),
        ("Ocean", P("#0284C7", "#2563EB", "#0C1A26", "#FDFEFF", "#EFF4F8", "#0F1C2E", "#D5E2F0")),
        ("Paper", P("#D84B40", "#2563EB", "#1F2937", "#FFFFFF", "#F4F5F7", "#E9EBEF", "#27303F")),
        ("Parchment", P("#B85C38", "#9A5B13", "#32281F", "#FFFDF8", "#F6F0E4", "#EBE1D0", "#4A392A")),
        ("Sage", P("#2F855A", "#0F766E", "#21352B", "#FBFDF9", "#EEF4EB", "#DFEADD", "#294332")),
        ("Lavender", P("#7657D5", "#6546C4", "#2D2940", "#FEFCFF", "#F3F0F8", "#E7E1F1", "#403650")),
        ("Midnight", P("#E5484D", "#6EA8FE", "#DEE3EA", "#14171D", "#191D24", "#0E1116", "#CFD6DF")),
        ("Nightshade", P("#A78BFA", "#8AB4F8", "#E2DDF0", "#171522", "#1C1930", "#100E1A", "#D5CFE8")),
        ("Cocoa", P("#E0A458", "#D08770", "#ECE1D3", "#1F1A15", "#262019", "#171310", "#E6DCCC")),
    ];

    private static Dictionary<string, string> P(string accent, string link, string text, string editorBg, string surface, string sidebarBg, string sidebarFg) => new()
    {
        ["accent"] = accent,
        ["link"] = link,
        ["text"] = text,
        ["editorBg"] = editorBg,
        ["surface"] = surface,
        ["sidebarBg"] = sidebarBg,
        ["sidebarFg"] = sidebarFg,
    };

    /// <summary>MacThemePalette.hex: #RGB or #RRGGBB, normalised to #RRGGBB.</summary>
    public static string? Hex(string input)
    {
        var value = input.Trim();
        if (value.Length is not (4 or 7) || value[0] != '#' || !value[1..].All(char.IsAsciiHexDigit))
        {
            return null;
        }
        var digits = value.Length == 4 ? string.Concat(value[1..].Select(c => new string(c, 2))) : value[1..];
        return "#" + digits.ToUpperInvariant();
    }

    public static Windows.UI.Color? Color(Dictionary<string, string>? palette, string role)
    {
        if (palette is null || !palette.TryGetValue(role, out var raw) || Hex(raw) is not { } hex)
        {
            return null;
        }
        var rgb = Convert.ToUInt32(hex[1..], 16);
        return Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    /// <summary>The name of the preset matching <paramref name="palette"/>, if any.</summary>
    public static string? Name(Dictionary<string, string>? palette) =>
        palette is null ? null : All.FirstOrDefault(preset => Roles.All(role => Hex(palette.GetValueOrDefault(role.Role, "")) == preset.Palette[role.Role])).Name;
}
