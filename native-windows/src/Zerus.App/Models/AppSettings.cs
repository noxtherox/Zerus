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

    /// <summary>The vault to open at launch: the last one used here, otherwise
    /// the CLI registry's default (read-only; the registry is never modified).</summary>
    public string? StartupVault()
    {
        if (LastVaultPath is { } last && Directory.Exists(last))
        {
            return last;
        }
        try
        {
            var record = Registry.Resolve(Registry.Load(Registry.DefaultPath()), selector: null);
            return Directory.Exists(record.Path) ? record.Path : null;
        }
        catch (RegistryException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
