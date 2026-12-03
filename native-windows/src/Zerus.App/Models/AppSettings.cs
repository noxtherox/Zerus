using System.Text.Json;
using System.Text.Json.Serialization;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>Per-device preferences for the WinUI app, stored privately under
/// <c>%LOCALAPPDATA%\Zerus\WinUI</c>. Never written into a vault.</summary>
public sealed partial class AppSettings
{
    public string? LastVaultPath { get; set; }

    // ---- Preferences (mirroring the macOS Settings; per device) ----

    /// <summary>"system", "light" or "dark". Light by default, like the Mac
    /// (<c>zerus.mac.appearance</c>); a saved choice is kept (the file always stores it).</summary>
    public string Appearance { get; set; } = "light";

    /// <summary>Custom palettes by role (accent, link, text, editorBg,
    /// surface, sidebarBg, sidebarFg) as #RRGGBB; null uses the system colours.</summary>
    public Dictionary<string, string>? LightPalette { get; set; }
    public Dictionary<string, string>? DarkPalette { get; set; }

    /// <summary>One of <see cref="NoteSorts"/>; macOS default "Newest".</summary>
    public string DefaultSort { get; set; } = "Newest";
    public string DateFormat { get; set; } = "DD/MM/YYYY";
    public string NoteFont { get; set; } = "system";
    public double LineHeight { get; set; } = 1.5;
    public double ParagraphSpacing { get; set; } = 0.5;
    public int NoteTextSize { get; set; } = 100;
    public int NoteWidth { get; set; } = 100;
    public string NoteAlignment { get; set; } = "center";
    public bool InspectorOpen { get; set; }

    /// <summary>The sidebar was hidden with the title-bar button or Ctrl+Alt+S.</summary>
    public bool SidebarHidden { get; set; }

    /// <summary>Sidebar shortcuts hidden on this PC, stored like macOS
    /// <c>zerus.mac.hiddenSidebarItems</c>: comma-separated "Search", "Tasks",
    /// "Links", "Files", "External Notes" (see <see cref="Sidebar.SidebarItems"/>).</summary>
    public string HiddenSidebarItems { get; set; } = string.Empty;

    /// <summary>Type @ or [[ to find and link a note (macOS "Note link shortcuts").</summary>
    public bool NoteLinkShortcuts { get; set; } = true;

    /// <summary>macOS "Code blocks" (off by default): add code blocks from the
    /// toolbar or by typing ``` + Enter. Existing code blocks stay editable.</summary>
    public bool CodeBlocks { get; set; }

    /// <summary>The link sheet's last destination, "note" or "web"
    /// (MacInlineLinkEditView "zerus.mac.editor.linkOption").</summary>
    public string LinkOption { get; set; } = "note";

    public static readonly string[] NoteSorts = ["Recently updated", "Least recently updated", "Newest", "Oldest", "Title: A–Z", "Title: Z–A"];
    public static readonly string[] DateFormats = ["DD/MM/YYYY", "MM/DD/YYYY", "YYYY-MM-DD", "DD.MM.YYYY"];
    public static readonly double[] LineHeights = [1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2.0];
    public static readonly double[] ParagraphSpacings = [0, 0.25, 0.5, 0.75, 1, 1.5];
    public static readonly int[] TextSizes = [80, 90, 100, 110, 125, 150];
    public static readonly int[] NoteWidths = [100, 85, 75, 60];

    private static AppSettings? _current;

    /// <summary>The settings shared by every window of this process.</summary>
    public static AppSettings Current => _current ??= Load();

    /// <summary>Raised after a preference changes (and was saved).</summary>
    public static event EventHandler? Changed;

    /// <summary>Saves and notifies windows to re-apply preferences.</summary>
    public void Apply()
    {
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>UI tests may point at a scratch file (ZERUS_SETTINGS_PATH);
    /// otherwise automation runs never write settings.</summary>
    private static string? TestPath => App.Automation ? Environment.GetEnvironmentVariable("ZERUS_SETTINGS_PATH") : null;

    private static string FilePath => TestPath ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Zerus",
        "WinUI",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJsonContext.Default.AppSettings) ?? new()
                : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        if (App.Automation && TestPath is null)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            NoteEdit.AtomicWrite(FilePath, JsonSerializer.Serialize(this, AppJsonContext.Default.AppSettings), expectedRevision: null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Preferences are a convenience; failing to save them must not block the app.
        }
    }

    /// <summary>The vault to open at launch: only one the user chose in this
    /// app. The CLI registry's default can be stale, and this app writes to
    /// the vault it opens, so it is never opened without asking.</summary>
    public string? StartupVault() =>
        LastVaultPath is { } last && Directory.Exists(last) ? last : null;

    /// <summary>Vault folders known to the Zerus CLI (read-only) that exist on
    /// this PC, offered as choices on the welcome screen.</summary>
    public static IReadOnlyList<(string Name, string Path)> KnownVaults()
    {
        try
        {
            return Registry.Load(Registry.DefaultPath()).Vaults
                .Select(vault => (vault.Name, Path: DisplayPath(vault.Path)))
                .Where(vault => Directory.Exists(vault.Path))
                .DistinctBy(vault => vault.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (RegistryException)
        {
            return [];
        }
    }

    /// <summary>Drops the <c>\\?\</c> long-path prefix the Tauri app stores.</summary>
    private static string DisplayPath(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
        : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
        : path;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
