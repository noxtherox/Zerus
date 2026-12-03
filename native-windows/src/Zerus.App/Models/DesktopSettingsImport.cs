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
    public sealed record Result(IReadOnlyList<string> Applied, IReadOnlyList<string> Skipped, string? DefaultFolder, VaultPreferences? Vault = null);

    /// <summary>The export's vault preferences (MacDesktopSettingsSnapshot.vault),
    /// applied to the vault open in this window, never to a path in the file.</summary>
    public sealed record VaultPreferences(IReadOnlyList<string> FolderOrder, IReadOnlyList<string> KeptOpenFolders, bool? HideSubtypeNotes);

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>A validated export (MacDesktopSettingsSnapshot), not yet applied.</summary>
    public sealed record Snapshot(
        string DateFormat, int InterfaceZoom, int NoteWidth, string NoteAlignment, string Appearance,
        Dictionary<string, string> LightTheme, Dictionary<string, string> DarkTheme, List<SavedTheme> SavedThemes,
        bool NoteLinkShortcuts, bool CodeBlocks, string? VaultName, string? DefaultFolder, VaultPreferences? Vault);

    public static Result Apply(byte[] bytes, AppSettings settings) => Apply(Read(bytes), settings);

    /// <summary>One reviewed value: its label and what it will be set to.</summary>
    public readonly record struct ReviewItem(string Label, string Value);

    /// <summary>Everything applying <paramref name="snapshot"/> changes, worded
    /// like MacDesktopSettingsImportView (palettes are listed separately).</summary>
    public static List<ReviewItem> Review(Snapshot snapshot)
    {
        static string OnOff(bool value) => value ? "On" : "Off";
        static string Title(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
        return
        [
            new("Appearance", Title(snapshot.Appearance)),
            new("Date format", snapshot.DateFormat),
            new("Interface zoom", snapshot.InterfaceZoom + "%"),
            new("Writing width", snapshot.NoteWidth + "%"),
            new("Column alignment", Title(snapshot.NoteAlignment)),
            new("Code blocks", OnOff(snapshot.CodeBlocks)),
            new("Note link shortcuts", OnOff(snapshot.NoteLinkShortcuts)),
        ];
    }

    /// <summary>The vault preferences to review, or null when the export has none.</summary>
    public static List<ReviewItem>? VaultReview(Snapshot snapshot)
    {
        if (snapshot.Vault is not { } vault) return null;
        static string List(IReadOnlyList<string> folders) => folders.Count == 0 ? "None" : string.Join(", ", folders);
        var items = new List<ReviewItem>
        {
            new("Default folder", string.IsNullOrEmpty(snapshot.DefaultFolder) ? "Automatic" : snapshot.DefaultFolder),
            new("Folder order", List(vault.FolderOrder)),
            new("Keep open", List(vault.KeptOpenFolders)),
        };
        if (vault.HideSubtypeNotes is { } hide) items.Add(new("Hide subtype notes", hide ? "On" : "Off"));
        return items;
    }

    /// <summary>Validates an export without changing anything.</summary>
    public static Snapshot Read(byte[] bytes)
    {
        if (bytes.Length > 256 * 1024) throw new InvalidDataException("Choose a desktop settings export smaller than 256 KB.");
        // Exports saved by Windows editors may start with a UTF-8 byte order mark.
        var content = bytes.AsMemory();
        if (content.Span.StartsWith(Utf8Bom)) content = content[3..];
        using var json = JsonDocument.Parse(content);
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
        if (!AppSettings.DateFormats.Contains(dateFormat) || !AppSettings.ZoomOptions.Contains(zoom) || !AppSettings.NoteWidths.Contains(width)
            || alignment is not ("left" or "center") || appearance is not ("light" or "dark" or "system"))
        {
            throw new InvalidDataException("The export contains unsupported desktop settings. Nothing was changed.");
        }
        var light = Palette(s.GetProperty("lightTheme"));
        var dark = Palette(s.GetProperty("darkTheme"));
        var saved = SavedThemes(s);
        var linkShortcuts = s.GetProperty("noteLinkShortcuts").GetBoolean();
        var codeBlocks = s.GetProperty("codeBlocks").GetBoolean();
        string? defaultFolder = null;
        string? vaultName = null;
        VaultPreferences? vaultPreferences = null;
        if (root.TryGetProperty("vault", out var vault) && vault.ValueKind == JsonValueKind.Object)
        {
            vaultName = vault.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
            defaultFolder = String(vault, "defaultNoteFolder");
            if (defaultFolder.Length > 0 && Zerus.Core.NoteOperations.ValidFolder(defaultFolder) is null)
            {
                throw new InvalidDataException("The export contains invalid vault preferences. Nothing was changed.");
            }
            bool? hideSubtypes = vault.TryGetProperty("hideSubtypeNotes", out var hide)
                ? hide.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw new InvalidDataException("The export contains invalid vault preferences. Nothing was changed."),
                }
                : null;
            vaultPreferences = new VaultPreferences(Folders(vault, "folderOrder"), Folders(vault, "keptOpenFolders"), hideSubtypes);
        }
        return new Snapshot(dateFormat, zoom, width, alignment, appearance, light, dark, saved, linkShortcuts, codeBlocks, vaultName, defaultFolder, vaultPreferences);
    }

    /// <summary>Applies a validated export's app preferences; the caller
    /// applies <see cref="Result.DefaultFolder"/> and <see cref="Result.Vault"/>
    /// to the open vault.</summary>
    public static Result Apply(Snapshot snapshot, AppSettings settings)
    {
        settings.DateFormat = snapshot.DateFormat;
        settings.NoteWidth = snapshot.NoteWidth;
        settings.NoteAlignment = snapshot.NoteAlignment;
        settings.Appearance = snapshot.Appearance;
        settings.LightPalette = new(snapshot.LightTheme);
        settings.DarkPalette = new(snapshot.DarkTheme);
        settings.NoteLinkShortcuts = snapshot.NoteLinkShortcuts;
        settings.CodeBlocks = snapshot.CodeBlocks;
        settings.InterfaceZoom = snapshot.InterfaceZoom;
        ThemeLibrary.Merge(snapshot.SavedThemes);
        settings.Apply();
        return new Result((string[])["Date format", "Interface zoom", "Writing width and alignment", "Note link shortcuts", "Appearance", "Light and dark palettes", "Saved themes"], [], string.IsNullOrEmpty(snapshot.DefaultFolder) ? null : snapshot.DefaultFolder, snapshot.Vault);
    }

    /// <summary>A folder list: at most 2000 vault-relative folders of at most
    /// 2048 bytes each (MacDesktopSettingsSnapshot limits); missing means none.</summary>
    private static List<string> Folders(JsonElement vault, string name)
    {
        var result = new List<string>();
        if (!vault.TryGetProperty(name, out var list) || list.ValueKind == JsonValueKind.Null) return result;
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 2000) throw new InvalidDataException("The export contains invalid vault preferences. Nothing was changed.");
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String
                || item.GetString() is not { Length: > 0 } folder
                || System.Text.Encoding.UTF8.GetByteCount(folder) > 2048
                || !Ordinary(folder))
            {
                throw new InvalidDataException("The export contains invalid vault preferences. Nothing was changed.");
            }
            if (!result.Contains(folder, StringComparer.Ordinal)) result.Add(folder);
        }
        return result;
    }

    /// <summary>A plain vault-relative folder path: "/"-separated non-empty
    /// parts, no "." or "..", backslashes, colons or control characters.</summary>
    private static bool Ordinary(string folder) =>
        folder.Split('/').All(part => part.Length > 0 && part is not ("." or "..")
            && !part.Contains('\\', StringComparison.Ordinal) && !part.Contains(':', StringComparison.Ordinal) && !part.Any(char.IsControl));

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException($"The export is missing {name}.");

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : throw new InvalidDataException($"The export is missing {name}.");

    /// <summary>Named palettes (MacDesktopSettingsSnapshot.savedThemes): at most
    /// 100, valid unique names, complete palettes.</summary>
    private static List<SavedTheme> SavedThemes(JsonElement settings)
    {
        var result = new List<SavedTheme>();
        if (!settings.TryGetProperty("savedThemes", out var list) || list.ValueKind != JsonValueKind.Array) throw new InvalidDataException("The export is missing savedThemes.");
        if (list.GetArrayLength() > 100) throw new InvalidDataException("The export contains unsupported desktop settings. Nothing was changed.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var theme in list.EnumerateArray())
        {
            string name;
            try
            {
                name = ThemeLibrary.CheckedName(String(theme, "name"));
            }
            catch (ThemeLibrary.ThemeException error)
            {
                throw new InvalidDataException(error.Message);
            }
            if (!names.Add(name)) throw new InvalidDataException("The export contains duplicate saved theme names.");
            result.Add(new SavedTheme { Name = name, Palette = Palette(theme.GetProperty("theme")) });
        }
        return result;
    }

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
