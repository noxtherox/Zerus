using System.Text;

namespace Zerus.Core.Tests;

/// <summary>CLI registration writes vaults.json and .zerus/vault.json the way
/// MacCLIVaultRegistry.prepare and VaultFiles.cliVaultManifest do
/// (JSONSerialization: pretty-printed, sorted keys, unescaped slashes).</summary>
public sealed class VaultRegistryFileTests : IDisposable
{
    private static readonly Guid Work = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Home = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-registry-{Guid.CreateVersion7()}");

    public VaultRegistryFileTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Registry => Path.Combine(_root, "config", "vaults.json");

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    [Fact]
    public void FirstRegistrationWritesTheMacFormat()
    {
        var vault = Path.Combine(_root, "Work");
        var write = VaultRegistryFile.Prepare(Registry, null, Work, "  Work  ", vault, makeDefault: false);
        var path = vault.Replace("\\", "\\\\", StringComparison.Ordinal);
        Assert.Equal(
            "{\n  \"defaultVaultId\" : \"11111111-1111-4111-8111-111111111111\",\n  \"vaults\" : [\n    {\n      \"id\" : \"11111111-1111-4111-8111-111111111111\",\n      \"name\" : \"Work\",\n      \"path\" : \"" + path + "\"\n    }\n  ],\n  \"version\" : 1\n}",
            Text(write.After));
        VaultRegistryFile.Apply(write);
        Assert.Equal(write.After, File.ReadAllBytes(Registry));
        // The typed reader (and the CLI) still understand it.
        Assert.Equal(Work, Core.Registry.Load(Registry).DefaultVaultId);
    }

    [Fact]
    public void UnknownKeysAreKeptAndRowsSortByName()
    {
        var before = Encoding.UTF8.GetBytes("""
            {"version": 1, "defaultVaultId": "22222222-2222-4222-8222-222222222222", "extra": {"keep": [1, 2]}, "vaults": [
              {"id": "22222222-2222-4222-8222-222222222222", "name": "notes 10", "path": "C:/Home", "color": "blue"},
              {"id": "33333333-3333-4333-8333-333333333333", "name": "Zeta", "path": "D:/Z"}
            ]}
            """);
        var write = VaultRegistryFile.Prepare(Registry, before, Work, "notes 9", @"C:\Work", makeDefault: false);
        Assert.Equal(
            "{\n  \"defaultVaultId\" : \"22222222-2222-4222-8222-222222222222\",\n  \"extra\" : {\n    \"keep\" : [\n      1,\n      2\n    ]\n  },\n  \"vaults\" : [\n"
            + "    {\n      \"id\" : \"11111111-1111-4111-8111-111111111111\",\n      \"name\" : \"notes 9\",\n      \"path\" : \"C:\\\\Work\"\n    },\n"
            + "    {\n      \"color\" : \"blue\",\n      \"id\" : \"22222222-2222-4222-8222-222222222222\",\n      \"name\" : \"notes 10\",\n      \"path\" : \"C:/Home\"\n    },\n"
            + "    {\n      \"id\" : \"33333333-3333-4333-8333-333333333333\",\n      \"name\" : \"Zeta\",\n      \"path\" : \"D:/Z\"\n    }\n  ],\n  \"version\" : 1\n}",
            Text(write.After));

        // Re-registering keeps the row's own unknown keys and becomes default when asked.
        var again = VaultRegistryFile.Prepare(Registry, write.After, Home, "Home", @"C:\Home", makeDefault: true);
        Assert.Contains("\"color\" : \"blue\",\n      \"id\" : \"22222222-2222-4222-8222-222222222222\",\n      \"name\" : \"Home\",\n      \"path\" : \"C:\\\\Home\"", Text(again.After), StringComparison.Ordinal);
        Assert.Throws<RegistryException>(() => VaultRegistryFile.Prepare(Registry, write.After, Work, "ZETA", @"C:\Other", false));
    }

    [Fact]
    public void UnsupportedOrChangedRegistriesAreKept()
    {
        Assert.Throws<RegistryException>(() => VaultRegistryFile.Prepare(Registry, Encoding.UTF8.GetBytes("""{"version": 2, "vaults": []}"""), Work, "Work", @"C:\Work", false));
        Assert.Throws<RegistryException>(() => VaultRegistryFile.Prepare(Registry, Encoding.UTF8.GetBytes("""{"version": 1, "vaults": [{"id": "x", "name": "A", "path": "B"}]}"""), Work, "Work", @"C:\Work", false));
        Assert.Throws<RegistryException>(() => VaultRegistryFile.Prepare(Registry, Encoding.UTF8.GetBytes("not json"), Work, "Work", @"C:\Work", false));

        var write = VaultRegistryFile.Prepare(Registry, null, Work, "Work", @"C:\Work", false);
        Directory.CreateDirectory(Path.GetDirectoryName(Registry)!);
        File.WriteAllText(Registry, "{}");
        Assert.Throws<RegistryException>(() => VaultRegistryFile.Apply(write));
        Assert.Equal("{}", File.ReadAllText(Registry));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Registry)!, ".zerus-registry-*"));
    }

    [Fact]
    public void RegistrationManifestIsTheMacIdentityAndKeepsAnExistingFile()
    {
        var manifest = CliMetadata.RegistrationManifest(_root);
        Assert.True(manifest.Creates);
        Assert.Equal(4, manifest.Id.Version);
        Assert.Equal("{\n  \"idsRequired\" : false,\n  \"metadataVersion\" : 0,\n  \"vaultId\" : \"" + manifest.Id.ToString("D") + "\",\n  \"version\" : 1\n}", Text(manifest.After));
        CliMetadata.ApplyRegistrationManifest(_root, manifest);
        Assert.Equal(manifest.After, File.ReadAllBytes(Path.Combine(_root, ".zerus", "vault.json")));
        Assert.False(Directory.Exists(Path.Combine(_root, ".zerus", "native-transactions")) && Directory.GetFiles(Path.Combine(_root, ".zerus", "native-transactions")).Length > 0);

        // A Rust-written identity with unknown keys is read and kept byte for byte.
        var rust = "{\n  \"version\": 1,\n  \"vaultId\": \"" + Home.ToString("D") + "\",\n  \"metadataVersion\": 1,\n  \"idsRequired\": true,\n  \"future\": 1\n}";
        File.WriteAllText(Path.Combine(_root, ".zerus", "vault.json"), rust);
        var existing = CliMetadata.RegistrationManifest(_root);
        Assert.False(existing.Creates);
        Assert.Equal(Home, existing.Id);
        Assert.Equal(rust, Text(existing.After));

        // Applying a stale review refuses instead of overwriting.
        Assert.Throws<NoteOperationException>(() => CliMetadata.ApplyRegistrationManifest(_root, manifest));
    }
}
