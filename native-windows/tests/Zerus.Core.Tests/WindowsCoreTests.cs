using System.Text;

namespace Zerus.Core.Tests;

/// <summary>Behaviour specific to the C# port: places where .NET defaults
/// differ from Rust and the port must not drift.</summary>
public sealed class WindowsCoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-win-{Guid.CreateVersion7()}");

    public WindowsCoreTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("3", true)]
    [InlineData("-2.5", true)]
    [InlineData("+.5", true)]
    [InlineData("5.", true)]
    [InlineData("1e3", true)]
    [InlineData("inf", true)]
    [InlineData("NaN", true)]
    [InlineData("1,000", false)]
    [InlineData(".", false)]
    [InlineData("1e", false)]
    [InlineData("0x10", false)]
    [InlineData("Infinity ", false)]
    [InlineData("٣", false)]
    public void numbers_follow_rust_float_grammar(string value, bool isNumber) =>
        Assert.Equal(isNumber, RustText.TryParseRustFloat(value, out _));

    [Fact]
    public void reads_and_writes_keep_the_byte_order_mark_and_line_endings()
    {
        var path = Path.Combine(_root, "Bom.md");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("---\r\nzerus-pinned: true\r\n---\r\n# Café\r\n")).ToArray();
        File.WriteAllBytes(path, bytes);

        var content = VaultFiles.ReadText(path);
        Assert.StartsWith("\uFEFF---", content, StringComparison.Ordinal);
        var revision = Metadata.ContentRevision(content);
        Assert.Equal("sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), revision);

        NoteEdit.AtomicWrite(path, content, revision);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void atomic_write_refuses_a_note_changed_since_it_was_read()
    {
        var path = Path.Combine(_root, "Note.md");
        File.WriteAllText(path, "# Original\n");
        var revision = Metadata.ContentRevision(VaultFiles.ReadText(path));
        File.WriteAllText(path, "# Changed elsewhere\n");

        var error = Assert.Throws<EditException>(() => NoteEdit.AtomicWrite(path, "# Mine\n", revision));
        Assert.Equal(EditErrorKind.Conflict, error.Kind);
        Assert.Equal("# Changed elsewhere\n", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void invalid_utf8_notes_fail_strict_scans_and_are_reported_by_tolerant_scans()
    {
        File.WriteAllText(Path.Combine(_root, "Good.md"), "# Good\n");
        File.WriteAllBytes(Path.Combine(_root, "Bad.md"), [0x23, 0x20, 0xC3, 0x28]);

        Assert.Throws<DecoderFallbackException>(() => Vault.Scan(_root));
        var skipped = new List<string>();
        var note = Assert.Single(Vault.Scan(_root, (path, _) => skipped.Add(path)));
        Assert.Equal("Good.md", note.Path);
        Assert.Equal(["Bad.md"], skipped);
    }

    [Fact]
    public void scan_order_titles_and_extensions_match_rust_paths()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a"));
        Directory.CreateDirectory(Path.Combine(_root, ".trash"));
        File.WriteAllText(Path.Combine(_root, "a", "z.md"), "");
        File.WriteAllText(Path.Combine(_root, "a-b.MD"), "###\n\nLater heading\n");
        File.WriteAllText(Path.Combine(_root, ".md"), "# Dotfile\n");
        File.WriteAllText(Path.Combine(_root, "notes.markdown"), "# Markdown\n");
        File.WriteAllText(Path.Combine(_root, ".trash", "Old.md"), "# Old\n");
        File.WriteAllText(Path.Combine(_root, "image.png"), "");

        var notes = Vault.Scan(_root);
        // Component-wise order: "a" < "a-b.MD" even though "a/" > "a-" bytewise.
        // As on the Mac, .markdown files and dotfiles are not notes.
        Assert.Equal([".trash/Old.md", "a/z.md", "a-b.MD"], notes.Select(note => note.Path));
        Assert.Equal("z", notes[1].Title);
        Assert.Equal("a-b", notes[2].Title);
    }

    [Fact]
    public void manifest_round_trips_in_the_mac_format()
    {
        // Written like the Mac's cliVaultManifest (JSONSerialization, pretty, sorted keys).
        var manifest = Vault.LoadOrCreateManifest(_root);
        var json = File.ReadAllText(Path.Combine(_root, ".zerus", "vault.json"));
        Assert.Equal("{\n  \"idsRequired\" : false,\n  \"metadataVersion\" : 0,\n  \"vaultId\" : \"" + manifest.VaultId.ToString("D") + "\",\n  \"version\" : 1\n}", json);
        Assert.Equal(4, manifest.VaultId.Version);
        Assert.Equal(manifest.VaultId, Vault.LoadOrCreateManifest(_root).VaultId);
    }

    [Fact]
    public void registry_reads_cli_json_and_resolves_selectors()
    {
        var path = Path.Combine(_root, "vaults.json");
        File.WriteAllText(path, """
            {
              "version": 1,
              "defaultVaultId": "019f7922-8fae-7733-8357-48b16a134c38",
              "vaults": [
                { "id": "019f7922-8fae-7733-8357-48b16a134c38", "name": "Work", "path": "C:\\Notes\\Work" }
              ]
            }
            """);
        var registry = Registry.Load(path);
        Assert.Equal("Work", Registry.Resolve(registry, null).Name);
        Assert.Equal("Work", Registry.Resolve(registry, "work").Name);
        Assert.Equal("Work", Registry.Resolve(registry, "019f7922").Name);
        Assert.Equal("Work", Registry.Resolve(registry, "C:/Notes/Work/").Name);
        Assert.Throws<RegistryException>(() => Registry.Resolve(registry, "Home"));

        Registry.Save(path, registry);
        Assert.Equal(registry.DefaultVaultId, Registry.Load(path).DefaultVaultId);
        Assert.Throws<RegistryException>(() => Registry.Load(WriteText("bad.json", """{ "vaults": [] }""")));
    }

    [Fact]
    public void ResourceCandidatesFollowTheAppleResolutionOrder()
    {
        string P(params string[] parts) => Path.Combine([_root, .. parts]);
        Assert.Equal(
            [P("Work", "Stories", "shot.png"), P("shot.png")],
            VaultFiles.ResourceCandidates("shot.png", "Work/Stories/Note.md", _root));
        Assert.Equal(
            [P("assets", "pasted 1.png"), P("Work", "assets", "pasted 1.png")],
            VaultFiles.ResourceCandidates("assets/pasted%201.png?x=1#top", "Work/Note.md", _root));
        Assert.Equal(
            [P("Work", "img.png"), P("img.png")],
            VaultFiles.ResourceCandidates("img.png", ".trash/Work/Note.md", _root));
        Assert.Equal([P("img.png")], VaultFiles.ResourceCandidates("../img.png", "Work/Note.md", _root));
        Assert.Equal([P("a.png")], VaultFiles.ResourceCandidates("a.png", "Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("../../secret.png", "Work/Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("https://example.com/a.png", "Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("C:/a.png", "Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("/a.png", "Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("a\\b.png", "Note.md", _root));
        Assert.Empty(VaultFiles.ResourceCandidates("", "Note.md", _root));
    }

    [Fact]
    public void ReconcileReportsNewChangedAndRemovedNotes()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        WriteText("Same.md", "same");
        WriteText("Edited.md", "before");
        WriteText(Path.Combine("Work", "Gone.md"), "gone");
        var known = Vault.Scan(_root).ToDictionary(note => note.Path);
        Assert.True(Vault.Reconcile(_root, known).IsEmpty);

        var edited = WriteText("Edited.md", "after");
        File.SetLastWriteTimeUtc(edited, DateTime.UtcNow.AddMinutes(1));
        Directory.Move(Path.Combine(_root, "Work"), Path.Combine(_root, "Projects"));
        WriteText("New.md", "new");
        WriteText(Path.Combine(".zerus", "x.md"), "hidden");

        var changes = Vault.Reconcile(_root, known);
        Assert.Equal(["Edited.md", "New.md", "Projects/Gone.md"], changes.Updated.Select(note => note.Path).Order(StringComparer.Ordinal));
        Assert.Equal("after", changes.Updated.Single(note => note.Path == "Edited.md").Content);
        Assert.Equal(["Work/Gone.md"], changes.Removed);
        Assert.Empty(changes.Unreadable);
    }

    private string WriteText(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
