namespace Zerus.Core.Tests;

public sealed class CliMetadataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-cli-metadata-{Guid.CreateVersion7()}");

    public CliMetadataTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Note(string path, string text)
    {
        var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void ReviewAddsIdsRenamesLegacyKeysAndPreparesTheManifest()
    {
        const string ready = "---\nzerus-id: 0190f0d1-2c3a-7b4e-8f00-0123456789ab\n---\n# Ready\n";
        Note("Ready.md", ready);
        Note("Work/Plan.md", "---\ngrimoire-pinned: true\nstatus: active\n---\n# Plan\r\nBody.\r\n");
        Note("Plain.md", "# Plain\n");
        Note(".trash/Old.md", "# Old\n");
        Note(".hidden/Skip.md", "# Skip\n");

        var review = CliMetadata.Prepare(_root);

        Assert.True(review.CanApply);
        Assert.Equal(4, review.NotesScanned);
        Assert.Equal(3, review.IdsAdded);
        Assert.Equal(1, review.KeysRenamed);
        Assert.Equal((string[])[".trash/Old.md", "Plain.md", "Work/Plan.md"], review.NoteChanges.Select(change => change.Path));
        Assert.Null(review.ManifestBefore);
        Assert.Matches("^\\{\n  \"idsRequired\" : true,\n  \"metadataVersion\" : 1,\n  \"vaultId\" : \"[0-9a-f-]{36}\",\n  \"version\" : 1\n\\}$", review.ManifestAfter);

        CliMetadata.Apply(review);

        Assert.Equal(ready, Read("Ready.md"));
        Assert.Matches("^---\nzerus-pinned: true\nstatus: active\nzerus-id: [0-9a-f-]{36}\n---\n# Plan\r\nBody.\r\n$", Read("Work/Plan.md"));
        Assert.Matches("^---\nzerus-id: [0-9a-f-]{36}\n---\n# Plain\n$", Read("Plain.md"));
        Assert.Equal("# Skip\n", Read(".hidden/Skip.md"));
        var manifest = Vault.ReadManifest(_root)!;
        Assert.Equal(1u, manifest.MetadataVersion);
        Assert.True(manifest.IdsRequired);

        // Prepared again: nothing left to change, the manifest is kept byte-for-byte.
        var again = CliMetadata.Prepare(_root);
        Assert.Empty(again.NoteChanges);
        Assert.False(again.ManifestChanges);
    }

    [Fact]
    public void DuplicateAndNoncanonicalIdsBlockTheReview()
    {
        Note("A.md", "---\nzerus-id: 0190f0d1-2c3a-7b4e-8f00-0123456789ab\n---\n# A\n");
        Note("B.md", "---\nzerus-id: 0190f0d1-2c3a-7b4e-8f00-0123456789ab\n---\n# B\n");
        Note("C.md", "---\nzerus-id: 0190F0D1-2C3A-7B4E-8F00-0123456789AC\n---\n# C\n");

        var review = CliMetadata.Prepare(_root);

        Assert.False(review.CanApply);
        Assert.Contains(review.Issues, issue => issue.StartsWith("A.md: another note", StringComparison.Ordinal));
        Assert.Contains(review.Issues, issue => issue.StartsWith("B.md: another note", StringComparison.Ordinal));
        Assert.Contains(review.Issues, issue => issue.StartsWith("C.md: zerus-id must use a lowercase", StringComparison.Ordinal));
        Assert.Throws<NoteOperationException>(() => CliMetadata.Apply(review));
        Assert.False(File.Exists(Path.Combine(_root, ".zerus", "vault.json")));
    }

    [Fact]
    public void ApplyRefusesWhenANoteChangedOrWasAddedAfterReview()
    {
        Note("A.md", "# A\n");
        var review = CliMetadata.Prepare(_root);
        Note("A.md", "# A edited\n");
        var changed = Assert.Throws<NoteOperationException>(() => CliMetadata.Apply(review));
        Assert.Contains("changed after CLI metadata review", changed.Message, StringComparison.Ordinal);
        Assert.Equal("# A edited\n", Read("A.md"));

        review = CliMetadata.Prepare(_root);
        Note("B.md", "# B\n");
        var added = Assert.Throws<NoteOperationException>(() => CliMetadata.Apply(review));
        Assert.Contains("added or removed", added.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExistingIdentityKeepsItsVaultId()
    {
        Note(".zerus/vault.json", "{\"version\":1,\"vaultId\":\"0190f0d1-2c3a-7b4e-8f00-0123456789ab\",\"metadataVersion\":0,\"idsRequired\":false}");
        var review = CliMetadata.Prepare(_root);
        Assert.Contains("\"vaultId\" : \"0190f0d1-2c3a-7b4e-8f00-0123456789ab\"", review.ManifestAfter, StringComparison.Ordinal);
        CliMetadata.Apply(review);
        Assert.Equal(Guid.Parse("0190f0d1-2c3a-7b4e-8f00-0123456789ab"), Vault.ReadManifest(_root)!.VaultId);
    }
}
