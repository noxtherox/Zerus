using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>
/// Device-local app state (recent vaults, vault icons, sidebar order, the
/// startup cache) under <c>%LOCALAPPDATA%\Zerus\WinUI</c>. Never inside a
/// vault. UI tests (<c>ZERUS_AUTOMATION=1</c>) use <c>ZERUS_DEVICE_DIR</c>
/// when set and otherwise neither read nor write it.
/// </summary>
internal static class DeviceStore
{
    /// <summary>The folder, or null under automation without an override.</summary>
    public static string? Folder =>
        App.Automation
            ? Environment.GetEnvironmentVariable("ZERUS_DEVICE_DIR") is { Length: > 0 } test ? test : null
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zerus", "WinUI");

    public static string? PathFor(params string[] parts) => Folder is { } folder ? Path.Combine([folder, .. parts]) : null;

    /// <summary>A short stable key for a vault folder (same as the navigation state).</summary>
    public static string VaultKey(string root) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16];

    public static T? Read<T>(string? path, JsonTypeInfo<T> type) where T : class
    {
        if (path is null) return null;
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), type) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Write<T>(string? path, T value, JsonTypeInfo<T> type)
    {
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NoteEdit.AtomicWrite(path, JsonSerializer.Serialize(value, type), expectedRevision: null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Device-local state is a convenience; failing to store it must not block the app.
            App.Log(error);
        }
    }
}
