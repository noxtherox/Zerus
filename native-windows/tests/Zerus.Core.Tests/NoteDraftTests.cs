using System.Text;
using Zerus.Core.Bulk;
using Zerus.Core.Recovery;

namespace Zerus.Core.Tests;

/// <summary>Ports of the note-draft parts of <c>MacRecoveryTests</c>.</summary>
public sealed class NoteDraftTests : IDisposable
{
    private const string Window = "6F9619FF-8B86-D011-B42D-00C04FC964FF";
    private readonly string _base = Path.Combine(Path.GetTempPath(), "zerus-drafts-" + Guid.NewGuid().ToString("N"));
    private readonly string _vault;
    private readonly NoteDrafts _drafts;

    public NoteDraftTests()
    {
        _vault = Path.Combine(_base, "Vault");
        Directory.CreateDirectory(Path.Combine(_vault, "Work"));
        _drafts = new NoteDrafts(Path.Combine(_base, "Drafts"));
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    [Fact]
    public void CheckpointUsesTheMacNameAndKeys()
    {
        const string baseline = "---\nzerus-id: a\n---\n# Plan\nOld/text\n";
        _drafts.Checkpoint(_vault, "Work/Plan.md", baseline, "# Plan\nNew/text\n", Window);
        var canonical = NoteDrafts.Canonical(_vault);
        var expected = Path.Combine(_drafts.Directory, Zerus.Core.History.HistoryText.Hash(canonical + "/Work/Plan.md") + "-" + Window + ".json");
        Assert.Equal(expected, _drafts.Location(_vault, "Work/Plan.md", Window));
        var json = File.ReadAllText(expected, Encoding.UTF8);
        Assert.Equal("{\"baseline\":\"---\\nzerus-id: a\\n---\\n# Plan\\nOld\\/text\\n\",\"body\":\"# Plan\\nNew\\/text\\n\",\"path\":\"Work\\/Plan.md\",\"vaultRoot\":"
            + System.Text.Json.JsonSerializer.Serialize(canonical).Replace("/", "\\/", StringComparison.Ordinal) + ",\"windowID\":\"" + Window + "\"}", json);

        var record = Assert.Single(_drafts.Snapshot(_vault).Records);
        Assert.Equal("Work/Plan.md", record.Path);
        Assert.Equal("---\nzerus-id: a\n---\n# Plan\nNew/text\n", record.Content);
        Assert.Equal("Plan", record.Title);
        Assert.Equal(Window, record.WindowId);
        Assert.Single(_drafts.Locations(_vault, "Work/Plan.md"));
        Assert.Equal("Work/Plan.md", _drafts.FirstRetained(_vault, ["Inbox.md", "Work/Plan.md"]));
        Assert.Null(_drafts.FirstRetained(_vault, ["Inbox.md"]));
    }

    [Fact]
    public void SnapshotSkipsOtherVaultsMismatchedNamesAndReportsUnreadableDrafts()
    {
        var other = Path.Combine(_base, "Other");
        Directory.CreateDirectory(other);
        _drafts.Checkpoint(other, "A.md", "A", "B", Window);
        _drafts.Checkpoint(_vault, "A.md", "A", "B", Window);
        File.WriteAllText(Path.Combine(_drafts.Directory, "broken.json"), "{");
        // A legacy record without vaultRoot/windowID is named by the hash alone.
        var legacy = Path.Combine(_drafts.Directory, Zerus.Core.History.HistoryText.Hash(NoteDrafts.Canonical(_vault) + "/Legacy.md") + ".json");
        File.WriteAllText(legacy, "{\"baseline\":\"x\",\"body\":\"y\",\"path\":\"Legacy.md\"}");
        // A record whose file name doesn't match its contents is ignored.
        File.WriteAllText(Path.Combine(_drafts.Directory, "0000-" + Window + ".json"), "{\"baseline\":\"x\",\"body\":\"y\",\"path\":\"../Escape.md\"}");

        var snapshot = _drafts.Snapshot(_vault);
        Assert.Equal(["A.md", "Legacy.md"], snapshot.Records.Select(record => record.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["A private note draft could not be read and was kept unchanged."], snapshot.Warnings);
        Assert.Null(snapshot.Records.Single(record => record.Path == "Legacy.md").WindowId);
    }

    [Fact]
    public void RecoverResumesOneMatchingBodyAndAsksForReviewOtherwise()
    {
        const string current = "# Note\nSaved\n";
        Assert.Equal(new NoteDraftRecovery(null, null, Array.Empty<NoteDraftRecord>()).Body, _drafts.Recover(_vault, "Note.md", current, new HashSet<string>()).Body);

        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nUnsaved\n", Window);
        var resumed = _drafts.Recover(_vault, "Note.md", current, new HashSet<string>());
        Assert.Equal("# Note\nUnsaved\n", resumed.Body);
        Assert.Single(resumed.Adopted);

        // A live peer's draft is left alone.
        Assert.Null(_drafts.Recover(_vault, "Note.md", current, new HashSet<string> { Window }).Body);

        // The note changed since: review, don't resume.
        var changed = _drafts.Recover(_vault, "Note.md", "# Note\nEdited elsewhere\n", new HashSet<string>());
        Assert.Null(changed.Body);
        Assert.Contains("Review Note recovery drafts", changed.Issue, StringComparison.Ordinal);

        // Two different bodies for the same baseline: review.
        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nOther window\n", Guid.NewGuid().ToString().ToUpperInvariant());
        Assert.Null(_drafts.Recover(_vault, "Note.md", current, new HashSet<string>()).Body);
    }

    [Fact]
    public void RemoveDeletesOwnAndUnchangedAdoptedDraftsAndRetireKeepsTextForReview()
    {
        const string current = "# Note\nSaved\n";
        var earlier = Guid.NewGuid().ToString().ToUpperInvariant();
        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nKept\n", earlier);
        var adopted = _drafts.Recover(_vault, "Note.md", current, new HashSet<string>()).Adopted;
        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nKept\n", Window);
        _drafts.Remove(_vault, "Note.md", Window, adopted);
        Assert.Empty(_drafts.Locations(_vault, "Note.md"));

        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nDiscarded in the editor\n", Window);
        _drafts.Retire(_vault, "Note.md", Window);
        var kept = Assert.Single(_drafts.Snapshot(_vault).Records);
        Assert.NotEqual(Window, kept.WindowId);
        Assert.Equal("# Note\nDiscarded in the editor\n", kept.Body);
        // Later checkpoints of this window don't overwrite it.
        _drafts.Checkpoint(_vault, "Note.md", current, "# Note\nNew\n", Window);
        Assert.Equal(2, _drafts.Snapshot(_vault).Records.Count);

        // A draft that changed after review is not discarded.
        File.AppendAllText(kept.File, " ");
        Assert.False(_drafts.Discard(kept));
    }

    [Fact]
    public void ExportWritesRetainedTextOutsideTheVaultAndDraftsFolder()
    {
        _drafts.Checkpoint(_vault, "Note.md", "---\na: b\n---\n# Note\n", "# Note\nRetained\n", Window);
        var record = Assert.Single(_drafts.Snapshot(_vault).Records);
        var outside = Path.Combine(_base, "Exported.md");
        _drafts.Export(record, _vault, outside);
        Assert.Equal("---\na: b\n---\n# Note\nRetained\n", File.ReadAllText(outside));
        Assert.Throws<IOException>(() => _drafts.Export(record, _vault, Path.Combine(_vault, "Copy.md")));
        Assert.Throws<IOException>(() => _drafts.Export(record, _vault, Path.Combine(_drafts.Directory, "Copy.md")));
        Assert.Throws<IOException>(() => _drafts.ExportText(_vault, "x", Path.Combine(_vault, "Work", "Copy.md")));
        _drafts.Checkpoint(_vault, "Note.md", "---\na: b\n---\n# Note\n", "# Note\nChanged\n", Window);
        Assert.Throws<IOException>(() => _drafts.Export(record, _vault, outside));
    }

    [Fact]
    public void BatchMovesRefuseNotesWithRetainedDrafts()
    {
        File.WriteAllText(Path.Combine(_vault, "Note.md"), "# Note\n");
        _drafts.Checkpoint(_vault, "Note.md", "# Note\n", "# Note\nUnsaved\n", Window);
        var review = NoteMoveBatch.Prepare(_vault, ["Note.md"], "Work", path => _drafts.HasRetained(_vault, path));
        Assert.Empty(review.Moves);
        Assert.Contains(review.Skipped, issue => issue.Path == "Note.md");
    }
}
