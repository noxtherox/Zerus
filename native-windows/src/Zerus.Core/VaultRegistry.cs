using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zerus.Core;

public sealed record VaultRecord
{
    [JsonPropertyOrder(0)] public required Guid Id { get; init; }
    [JsonPropertyOrder(1)] public required string Name { get; init; }
    [JsonPropertyOrder(2)] public required string Path { get; init; }
}

/// <summary>The CLI's vault list (<c>%APPDATA%\zerus\vaults.json</c>), shared
/// with the Tauri app and the <c>zerus</c> command-line tool.</summary>
public sealed class VaultRegistry
{
    [JsonPropertyOrder(0)] public required uint Version { get; set; }
    [JsonPropertyOrder(1)] public Guid? DefaultVaultId { get; set; }
    [JsonPropertyOrder(2)] public required List<VaultRecord> Vaults { get; set; }
}

public sealed class RegistryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Port of <c>zerus-core/src/registry.rs</c>.</summary>
public static class Registry
{
    /// <summary>Rust <c>dirs::config_dir()</c> is the roaming AppData folder on Windows.</summary>
    public static string DefaultPath()
    {
        var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(config))
        {
            throw new RegistryException("could not determine the user configuration directory");
        }
        return Path.Combine(config, "zerus", "vaults.json");
    }

    public static VaultRegistry Load(string path)
    {
        if (!File.Exists(path))
        {
            return new VaultRegistry { Version = 1, Vaults = [] };
        }
        string raw;
        try
        {
            raw = VaultFiles.ReadText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            throw new RegistryException($"could not read the vault registry: {error.Message}", error);
        }
        try
        {
            return JsonSerializer.Deserialize(raw, CoreJsonContext.Default.VaultRegistry)
                ?? throw new RegistryException("the vault registry is invalid: null");
        }
        catch (JsonException error)
        {
            throw new RegistryException($"the vault registry is invalid: {error.Message}", error);
        }
    }

    public static void Save(string path, VaultRegistry registry)
    {
        try
        {
            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))
                ?? throw new RegistryException("could not determine the user configuration directory");
            Directory.CreateDirectory(parent);
            var temporary = System.IO.Path.ChangeExtension(path, $"tmp-{Environment.ProcessId}");
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(registry, CoreJsonContext.Default.VaultRegistry));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new RegistryException($"could not save the vault registry: {error.Message}", error);
        }
    }

    public static VaultRecord Resolve(VaultRegistry registry, string? selector)
    {
        if (selector is not null)
        {
            var normalized = selector.ToLowerInvariant();
            return registry.Vaults.FirstOrDefault(vault =>
                    vault.Name.Equals(selector, StringComparison.OrdinalIgnoreCase)
                    || vault.Id.ToString("D") == normalized
                    || vault.Id.ToString("D").StartsWith(normalized, StringComparison.Ordinal)
                    || SamePath(vault.Path, selector))
                ?? throw new RegistryException($"no vault matches '{selector}'");
        }
        var id = registry.DefaultVaultId ?? throw new RegistryException("no default Zerus vault is configured");
        return registry.Vaults.FirstOrDefault(vault => vault.Id == id)
            ?? throw new RegistryException("no default Zerus vault is configured");
    }

    /// <summary>Component-wise comparison like Rust <c>Path</c> equality.</summary>
    private static bool SamePath(string left, string right)
    {
        static string[] Components(string path) =>
            path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                .Where((part, index) => part != "." || index == 0)
                .ToArray();
        return Components(left).SequenceEqual(Components(right), StringComparer.Ordinal)
            && (left.StartsWith('/') || left.StartsWith('\\')) == (right.StartsWith('/') || right.StartsWith('\\'));
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(VaultManifest))]
[JsonSerializable(typeof(VaultRegistry))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;
