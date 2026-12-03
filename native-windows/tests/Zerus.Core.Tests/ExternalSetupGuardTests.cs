using System.Text;
using Zerus.Core.Links.External;

namespace Zerus.Core.Tests;

/// <summary>MacAgentExternalDrafts for CLI setup: connected-file recovery
/// drafts of files inside the vault block metadata changes.</summary>
public sealed class ExternalSetupGuardTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), $"zerus-external-guard-{Guid.CreateVersion7()}");

    public ExternalSetupGuardTests() => Directory.CreateDirectory(_base);

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private string Vault => Path.Combine(_base, "Vault");

    private string File(string relative, string text)
    {
        var path = Path.Combine(_base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void OnlyRelatedUnsavedDraftsBlockSetup()
    {
        var store = new ExternalNotes(Path.Combine(_base, "Device", "ExternalNotes"));
        var inside = store.Open(File("Vault/Inside.md", "# Inside\n"));
        var outside = store.Open(File("Elsewhere/Outside.md", "# Outside\n"));
        Assert.True(ExternalSetupGuard.Related(inside.Path, Vault));
        Assert.False(ExternalSetupGuard.Related(outside.Path, Vault));
        Assert.False(ExternalSetupGuard.Related(Path.Combine(_base, "Vault2", "A.md"), Vault));

        // A draft equal to the file, or one for an unrelated file, is fine.
        store.KeepDraft(ExternalDraft.Create(inside.Entry.Id, "Inside.md", inside.Bytes, "# Inside\n"), null);
        store.KeepDraft(ExternalDraft.Create(outside.Entry.Id, "Outside.md", outside.Bytes, "# Outside edited\n"), null);
        ExternalSetupGuard.CheckDrafts(store, Vault);

        var clean = store.Draft(inside.Entry.Id);
        store.KeepDraft(ExternalDraft.Create(inside.Entry.Id, "Inside.md", inside.Bytes, "# Inside edited\n"), clean);
        var error = Assert.Throws<NoteOperationException>(() => ExternalSetupGuard.CheckDrafts(store, Vault));
        Assert.Equal("A connected-file recovery draft exists for Inside.md. Save or resolve it before applying CLI metadata changes.", error.Message);
    }

    [Fact]
    public void MissingFilesStayProtectedAndUnreadableDraftsBlock()
    {
        var store = new ExternalNotes(Path.Combine(_base, "Device", "ExternalNotes"));
        var moved = store.Open(File("Elsewhere/Moved.md", "# Moved\n"));
        store.KeepDraft(ExternalDraft.Create(moved.Entry.Id, "Moved.md", moved.Bytes, "# Moved edited\n"), null);
        System.IO.File.Delete(moved.Path);
        Assert.Throws<NoteOperationException>(() => ExternalSetupGuard.CheckDrafts(store, Vault));

        var other = new ExternalNotes(Path.Combine(_base, "Device2", "ExternalNotes"));
        var inside = other.Open(File("Vault/Note.md", "# Note\n"));
        Directory.CreateDirectory(Path.Combine(other.Directory, "Drafts"));
        System.IO.File.WriteAllText(Path.Combine(other.Directory, "Drafts", ExternalNotes.Upper(inside.Entry.Id) + ".json"), "not json", Encoding.UTF8);
        Assert.Equal("The connected-file recovery draft for Note.md is unreadable. Resolve it before applying CLI metadata changes.",
            Assert.Throws<NoteOperationException>(() => ExternalSetupGuard.CheckDrafts(other, Vault)).Message);
    }

    [Fact]
    public void CliMetadataApplyRunsTheDraftCheckBeforeWriting()
    {
        File("Vault/Plain.md", "# Plain\n");
        var review = CliMetadata.Prepare(Vault);
        Assert.Throws<NoteOperationException>(() => CliMetadata.Apply(review, () => throw new NoteOperationException("held")));
        Assert.Equal("# Plain\n", System.IO.File.ReadAllText(Path.Combine(Vault, "Plain.md")));
        Assert.False(System.IO.File.Exists(Path.Combine(Vault, ".zerus", "vault.json")));
    }
}
