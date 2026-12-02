using System.Text.Json;

namespace Zerus.App.Models;

/// <summary>
/// "Import Desktop Settings…" (macOS MacDesktopSettingsImport): reads the
/// Tauri app's <c>zerus-desktop-settings</c> v1 export, validates everything
/// first, then applies the preferences this app supports. Nothing changes if
/// any value is invalid.
/// </summary>
internal static class DesktopSettingsImport
{
    public sealed record Result(IReadOnlyList<string> Applied, IReadOnlyList<string> Skipped, string? DefaultFolder);

    public static Result Apply(byte[] bytes, AppSettings settings)
    {
        if (bytes.Length > 256 * 1024) throw new InvalidDataException("Choose a desktop settings export smaller than 256 KB.");
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || String(root, "format") != "zerus-desktop-settings" || Int(root, "version") != 1)
        {
            throw new InvalidDataException("This is not a supported Zerus desktop settings export.");
        }
        var s = root.GetProperty("settings");
        var dateFormat = String(s, "dateFormat");
        var zoom = Int(s, "interfaceZoom");
        var width = Int(s, "noteWidth");
        var alignment = String(s, "noteAlignment");
        var appearance = String(s, "appearance");
        if (!AppSettings.DateFormats.Contains(dateFormat) || !AppSettings.TextSizes.Contains(zoom) || !AppSettings.NoteWidths.Contains(width)
            || alignment is not ("left" or "center") || appearance is not ("light" or "dark" or "system"))
        {
            throw new InvalidDataException("The export contains unsupported desktop settings. Nothing was changed.");
        }
        var light = Palette(s.GetProperty("lightTheme"));
        var dark = Palette(s.GetProperty("darkTheme"));
        var linkShortcuts = s.GetProperty("noteLinkShortcuts").GetBoolean();
        var codeBlocks = s.GetProperty("codeBlocks").GetBoolean();
        string? defaultFolder = null;
        if (root.TryGetProperty("vault", out var vault) && vault.ValueKind == JsonValueKind.Object)
        {
            defaultFolder = String(vault, "defaultNoteFolder");
            if (defaultFolder.Length > 0 && Zerus.Core.NoteOperations.ValidFolder(defaultFolder) is null)
            {
                throw new InvalidDataException("The export contains invalid vault preferences. Nothing was changed.");
            }
        }

        settings.DateFormat = dateFormat;
        settings.NoteWidth = width;
        settings.NoteAlignment = alignment;
        settings.Appearance = appearance;
        settings.LightPalette = light;
        settings.DarkPalette = dark;
        settings.NoteLinkShortcuts = linkShortcuts;
        settings.CodeBlocks = codeBlocks;
        settings.Apply();
        var skipped = new List<string> { "Interface zoom", "Saved themes" };
        if (vault.ValueKind == JsonValueKind.Object) skipped.Add("Folder order and kept-open folders");
        return new Result((string[])["Date format", "Writing width and alignment", "Note link shortcuts", "Appearance", "Light and dark palettes"], skipped, string.IsNullOrEmpty(defaultFolder) ? null : defaultFolder);
    }

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException($"The export is missing {name}.");

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : throw new InvalidDataException($"The export is missing {name}.");

    /// <summary>A complete seven-role palette (MacDesktopSettingsSnapshot.palette).</summary>
    private static Dictionary<string, string> Palette(JsonElement element)
    {
        var palette = new Dictionary<string, string>();
        foreach (var (role, _) in ThemePresets.Roles)
        {
            if (!element.TryGetProperty(role, out var value) || value.ValueKind != JsonValueKind.String || ThemePresets.Hex(value.GetString()!) is not { } hex)
            {
                throw new InvalidDataException("The export contains an incomplete or invalid colour palette.");
            }
            palette[role] = hex;
        }
        return palette;
    }
}
