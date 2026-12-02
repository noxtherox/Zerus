using System.Text.Json;
using System.Text.Json.Serialization;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>Per-device preferences for the WinUI app, stored privately under
/// <c>%LOCALAPPDATA%\Zerus\WinUI</c>. Never written into a vault.</summary>
public sealed class AppSettings
{
    public string? LastVaultPath { get; set; }

    private static string FilePath => System.IO.Path.Combine(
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
        if (App.Automation)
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
