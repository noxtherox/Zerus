namespace Zerus.Core.Tests;

/// <summary>Direct ports of the <c>#[test]</c> functions in
/// <c>src-tauri/crates/zerus-core</c>. Keep fixtures byte-identical to the
/// Rust tests so both implementations stay in lockstep.</summary>
public sealed class PathTests
{
    [Fact]
    public void accepts_portable_nested_note_paths() =>
        Assert.Null(PortablePath.Validate("Work/Client Notes/Plan.md"));

    [Fact]
    public void rejects_parent_traversal_and_absolute_paths()
    {
        Assert.Equal(new PortablePathError(PortablePathErrorKind.UnsafeSegment), PortablePath.Validate("../outside.md"));
        Assert.Equal(new PortablePathError(PortablePathErrorKind.Absolute), PortablePath.Validate("C:\\Notes\\Plan.md"));
    }

    [Fact]
    public void rejects_windows_reserved_names_and_case_variants() =>
        Assert.Equal(new PortablePathError(PortablePathErrorKind.ReservedName, "con.md"), PortablePath.Validate("work/con.md"));

    [Fact]
    public void rejects_nonportable_characters_and_endings()
    {
        Assert.Equal(new PortablePathError(PortablePathErrorKind.InvalidCharacter, "Plan?.md"), PortablePath.Validate("work/Plan?.md"));
        Assert.Equal(new PortablePathError(PortablePathErrorKind.InvalidEnding, "Plan. "), PortablePath.Validate("work/Plan. "));
    }

    [Fact]
    public void finds_case_insensitive_collisions_deterministically()
    {
        var groups = PortablePath.FindCaseInsensitiveCollisions(["Work/Plan.md", "work/plan.md", "Other.md"]);
        var group = Assert.Single(groups);
        Assert.Equal(["Work/Plan.md", "work/plan.md"], group);
    }
}

public sealed class FrontmatterTests
{
    [Fact]
    public void parses_flat_properties_and_preserves_body()
    {
        const string content = "---\nstatus: draft\npriority: 3\ntags:\n  - cli\n  - rust\n---\n# Note\n\nBody\n";
        var properties = Frontmatter.NoteProperties(content);
        Assert.Equal(PropertyValue.FromString("draft"), properties["status"]);
        Assert.Equal(PropertyValue.FromNumber(3.0), properties["priority"]);
        Assert.Equal(PropertyValue.FromList(["cli", "rust"]), properties["tags"]);
        Assert.Equal("# Note\n\nBody\n", Frontmatter.NoteBody(content));
        Assert.Equal("Note", Frontmatter.NoteTitle(content, "Fallback"));
    }

    [Fact]
    public void decodes_json_quoted_list_values_used_by_attachment_metadata()
    {
        const string content = "---\nzerus-attachments:\n  - \"{\\\"id\\\":\\\"attachment-1\\\"}\"\n---\n# Note\n";
        var properties = Frontmatter.NoteProperties(content);
        Assert.Equal(PropertyValue.FromList(["{\"id\":\"attachment-1\"}"]), properties["zerus-attachments"]);
    }
}

public sealed class MetadataTests
{
    private static readonly Guid Id = Guid.Parse("019f7922-8fae-7733-8357-48b16a134c38");

    [Fact]
    public void native_bom_notes_keep_identity_body_and_prefix_during_preparation()
    {
        foreach (var prefix in new[] { "", "\uFEFF", "\uFEFF\uFEFF" })
        {
            foreach (var newline in new[] { "\n", "\r\n" })
            {
                var body = $"# Café{newline}{newline}Keep my text.{newline}";
                var original = $"{prefix}---{newline}zerus-id: {Id}{newline}Foreign: keep{newline}---{newline}{body}";
                Assert.Equal(Id, Metadata.ReadNoteMetadata(original).Id);
                Assert.Equal(body, Frontmatter.NoteBody(original));
                var unchanged = Metadata.PlanNoteMetadataMigration(original, Guid.CreateVersion7(), false, false);
                Assert.False(unchanged.Changed);
                Assert.Equal(original, unchanged.NextContent);
                var edited = NoteEdit.SetProperty(original, "Status", "ready");
                Assert.StartsWith($"{prefix}---{newline}", edited, StringComparison.Ordinal);
                Assert.Equal(body, Frontmatter.NoteBody(edited));
                Assert.Equal(Id, Metadata.ReadNoteMetadata(edited).Id);
                var headerless = $"{prefix}{body}";
                var prepared = Metadata.PlanNoteMetadataMigration(headerless, Id, false, false);
                Assert.StartsWith($"{prefix}---{newline}", prepared.NextContent, StringComparison.Ordinal);
                Assert.Equal(body, Frontmatter.NoteBody(prepared.NextContent));
                var legacy = original.Replace("zerus-id:", "grimoire-id:", StringComparison.Ordinal);
                Assert.Equal(original, Metadata.PlanNoteMetadataMigration(legacy, Guid.CreateVersion7(), false, false).NextContent);
            }
        }
    }

    [Fact]
    public void native_reserved_scalars_allow_comments_and_ignore_nested_foreign_keys()
    {
        var source = $"---\nzerus-id: '{Id}' # keep ID\nzerus-pinned: true # keep pin\nzerus-archived: \"false\" # keep archive\nForeign:\n  zerus-id: not-a-note-id\n---\n# Note\n";
        var metadata = Metadata.ReadNoteMetadata(source);
        Assert.Equal(Id, metadata.Id);
        Assert.True(metadata.Pinned);
        Assert.False(metadata.Archived);
        Assert.Equal(source, Metadata.PlanNoteMetadataMigration(source, Guid.CreateVersion7(), false, false).NextContent);
        const string nested = "---\nForeign:\n  zerus-id: not-a-note-id\n---\n# Note\n";
        Assert.Null(Metadata.ReadNoteMetadata(nested).Id);
    }

    [Fact]
    public void indented_yaml_delimiters_do_not_end_frontmatter()
    {
        foreach (var newline in new[] { "\n", "\r\n" })
        {
            var source = $"---{newline}note: |{newline}  ---{newline}zerus-id: {Id}{newline}---{newline}# Body{newline}";
            Assert.Equal(Id, Metadata.ReadNoteMetadata(source).Id);
            Assert.Equal($"# Body{newline}", Frontmatter.NoteBody(source));
            var edited = NoteEdit.SetProperty(source, "Status", "ready");
            Assert.Equal(Id, Metadata.ReadNoteMetadata(edited).Id);
            Assert.Contains($"note: |{newline}  ---{newline}", edited, StringComparison.Ordinal);
            Assert.Equal($"# Body{newline}", Frontmatter.NoteBody(edited));
        }
    }

    [Fact]
    public void plans_new_frontmatter_without_touching_the_body()
    {
        var plan = Metadata.PlanNoteMetadataMigration("# Note\n\nBody\n", Id, true, false);
        Assert.Equal("---\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\nzerus-pinned: true\n---\n# Note\n\nBody\n", plan.NextContent);
        Assert.True(plan.Changed);
        Assert.Equal(Id, plan.Metadata.Id);
        Assert.True(plan.Metadata.Pinned);
    }

    [Fact]
    public void appends_to_existing_frontmatter_and_preserves_raw_lines()
    {
        const string content = "---\nstatus: draft\n# preserved comment\n---\n# Note\n";
        var plan = Metadata.PlanNoteMetadataMigration(content, Id, false, true);
        Assert.Equal("---\nstatus: draft\n# preserved comment\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\nzerus-archived: true\n---\n# Note\n", plan.NextContent);
        Assert.True(plan.Metadata.Archived);
        Assert.False(plan.Metadata.Pinned);
    }

    [Fact]
    public void migration_is_idempotent()
    {
        var first = Metadata.PlanNoteMetadataMigration("# Note\n", Id, true, false);
        var second = Metadata.PlanNoteMetadataMigration(first.NextContent, Guid.CreateVersion7(), true, false);
        Assert.False(second.Changed);
        Assert.Equal(first.NextContent, second.NextContent);
    }

    [Fact]
    public void renames_all_legacy_reserved_keys_without_changing_the_note_id()
    {
        const string content = "---\ngrimoire-id: 019f7922-8fae-7733-8357-48b16a134c38\ngrimoire-pinned: true\ngrimoire-file-id: file-1\n---\n# Note\n";
        var plan = Metadata.PlanNoteMetadataMigration(content, Guid.CreateVersion7(), false, false);
        Assert.Equal(Id, plan.Metadata.Id);
        Assert.True(plan.Metadata.Pinned);
        Assert.False(plan.IdAdded);
        Assert.Equal(3, plan.LegacyKeysRenamed);
        Assert.Contains("zerus-id: 019f7922-8fae-7733-8357-48b16a134c38", plan.NextContent, StringComparison.Ordinal);
        Assert.Contains("zerus-file-id: file-1", plan.NextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("grimoire-", plan.NextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void blocks_conflicting_legacy_and_zerus_keys()
    {
        const string content = "---\ngrimoire-id: 019f7922-8fae-7733-8357-48b16a134c38\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c39\n---\n";
        var error = Assert.Throws<MetadataException>(() => Metadata.PlanNoteMetadataMigration(content, Guid.CreateVersion7(), false, false));
        Assert.Equal(MetadataErrorKind.LegacyKeyCollision, error.Kind);
    }

    [Fact]
    public void preserves_crlf_line_endings()
    {
        var plan = Metadata.PlanNoteMetadataMigration("---\r\nstatus: draft\r\n---\r\n# Note\r\n", Id, false, false);
        Assert.Equal("---\r\nstatus: draft\r\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\r\n---\r\n# Note\r\n", plan.NextContent);
    }

    [Fact]
    public void rejects_duplicate_reserved_keys()
    {
        const string content = "---\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\nZerus-ID: 019f7922-8fae-7733-8357-48b16a134c38\n---\n";
        var error = Assert.Throws<MetadataException>(() => Metadata.ReadNoteMetadata(content));
        Assert.Equal(MetadataErrorKind.DuplicateKey, error.Kind);
        Assert.Equal(Metadata.ZerusIdKey, error.Key);
    }

    [Fact]
    public void vault_preview_summarizes_hidden_changes()
    {
        var preview = Metadata.PlanVaultMetadataMigration(
        [
            new MigrationNoteInput("work/One.md", "# One\n", LegacyPinned: true, LegacyArchived: false),
            new MigrationNoteInput("archive/Two.md", "# Two\n", LegacyPinned: false, LegacyArchived: true),
        ]);
        Assert.True(preview.CanApply);
        Assert.Equal(2, preview.Summary.NotesScanned);
        Assert.Equal(2, preview.Summary.NotesChanged);
        Assert.Equal(2, preview.Summary.IdsAdded);
        Assert.Equal(1, preview.Summary.PinnedAdded);
        Assert.Equal(1, preview.Summary.ArchivedAdded);
    }

    [Fact]
    public void vault_preview_blocks_duplicate_ids()
    {
        const string content = "---\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\n---\n# Note\n";
        var preview = Metadata.PlanVaultMetadataMigration(
        [
            new MigrationNoteInput("One.md", content, false, false),
            new MigrationNoteInput("Two.md", content, false, false),
        ]);
        Assert.False(preview.CanApply);
        Assert.Equal(2, preview.Issues.Count);
        Assert.All(preview.Issues, issue => Assert.Equal("duplicate_id", issue.Code));
    }
}

public sealed class EditTests
{
    [Fact]
    public void edits_properties_and_hides_false_state()
    {
        var note = "---\nstatus: draft\nzerus-pinned: true\n---\n# Note\n";
        note = NoteEdit.SetProperty(note, "status", "done");
        note = NoteEdit.SetNoteState(note, pinned: false, archived: true);
        Assert.Contains("status: done", note, StringComparison.Ordinal);
        Assert.DoesNotContain(Metadata.ZerusPinnedKey, note, StringComparison.Ordinal);
        Assert.Contains("zerus-archived: true", note, StringComparison.Ordinal);
    }

    [Fact]
    public void property_edits_refuse_unterminated_frontmatter()
    {
        foreach (var prefix in new[] { "", "\uFEFF" })
        {
            var source = $"{prefix}---\nForeign: never closed\n";
            var error = Assert.Throws<EditException>(() => NoteEdit.SetProperty(source, "Status", "ready"));
            Assert.Contains("frontmatter is not terminated", error.Message, StringComparison.Ordinal);
            Assert.Throws<EditException>(() => NoteEdit.SetProperty(source, "Status", null));
            Assert.Throws<EditException>(() => NoteEdit.EnsureNoteId(source));
        }
    }

    [Fact]
    public void internal_edits_are_limited_to_reserved_keys()
    {
        var note = "---\nzerus-file-path: old.pdf\n---\n# Note\n";
        note = NoteEdit.SetReservedProperty(note, "zerus-file-path", "new.pdf");
        Assert.Contains("zerus-file-path: new.pdf", note, StringComparison.Ordinal);
        Assert.Throws<EditException>(() => NoteEdit.SetReservedProperty(note, "status", "done"));
    }
}

public sealed class VaultTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-core-{Guid.CreateVersion7()}");

    public VaultTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void scans_notes_without_following_hidden_directories()
    {
        Directory.CreateDirectory(Path.Combine(_root, "work"));
        Directory.CreateDirectory(Path.Combine(_root, ".zerus"));
        File.WriteAllText(Path.Combine(_root, "work", "Plan.md"), "# Plan\n");
        File.WriteAllText(Path.Combine(_root, ".zerus", "Hidden.md"), "# Hidden\n");
        var note = Assert.Single(Vault.Scan(_root));
        Assert.Equal("work/Plan.md", note.Path);
    }

    [Fact]
    public void diagnostics_report_missing_ids()
    {
        File.WriteAllText(Path.Combine(_root, "Note.md"), "# Note\n");
        var report = Vault.Diagnose(_root);
        Assert.Equal(1, report.MissingIds);
        Assert.True(report.Healthy);
    }
}
