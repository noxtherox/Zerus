using System.Text;
using Zerus.Core.Links.External;

namespace Zerus.Core.Tests;

/// <summary>MacExternalSession's opening, refresh and draft rules, and
/// MacExternalDraftExport's protected destinations and verification.</summary>
public sealed class ExternalEditingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-external-editing-{Guid.CreateVersion7()}");
    private static readonly Guid Id = Guid.Parse("8f5b7a3e-3a43-4bf0-9c43-1e8a7a1f2a10");
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    public ExternalEditingTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ExternalSnapshot Snapshot(byte[] bytes, string path = "C:\\Notes\\Plan.md") =>
        new(new ExternalEntry(Id, "Plan.md", path, DateTimeOffset.UnixEpoch), bytes, DateTimeOffset.UnixEpoch);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void OpensTheRecoveryDraftInsteadOfTheOriginal()
    {
        var original = Utf8("# Plan\n");
        var snapshot = Snapshot(original);
        Assert.Equal(new ExternalOpening("# Plan\n", false, false, false, null), ExternalEditing.Open(snapshot, null));
        // A clean draft (matching the file) opens the file.
        Assert.False(ExternalEditing.Open(snapshot, ExternalDraft.Create(Id, "Plan.md", original, "# Plan\n")).Recovered);
        // Unsaved text written against these bytes: shown, dirty, savable.
        var opening = ExternalEditing.Open(snapshot, ExternalDraft.Create(Id, "Plan.md", original, "# Plan\nTyped.\n"));
        Assert.Equal(new ExternalOpening("# Plan\nTyped.\n", true, true, false, null), opening);
        // Another file's draft is never shown.
        Assert.False(ExternalEditing.Open(snapshot, ExternalDraft.Create(Guid.NewGuid(), "Plan.md", original, "Other")).Recovered);
    }

    [Fact]
    public void ADraftWhoseOriginalChangedIsAConflict()
    {
        var before = Utf8("# Plan\n");
        var now = Snapshot(Utf8("# Plan\nEdited elsewhere.\n"));
        var draft = ExternalDraft.Create(Id, "Plan.md", before, "# Plan\nTyped here.\n");
        var opening = ExternalEditing.Open(now, draft);
        Assert.True(opening.Conflict);
        Assert.Equal("# Plan\nTyped here.\n", opening.Text);
        Assert.Equal("The original changed while this draft was closed. Your recovered draft is kept. Export it before reloading the original.", opening.Failure);
        // Later edits keep the old baseline, so the conflict survives reopening.
        Assert.Equal(before, ExternalEditing.DraftBaseline(now, draft, conflict: true));
        Assert.Equal(now.Bytes, ExternalEditing.DraftBaseline(now, draft, conflict: false));
        // A draft equal to the changed file is not a conflict.
        Assert.False(ExternalEditing.Open(now, ExternalDraft.Create(Id, "Plan.md", before, "# Plan\nEdited elsewhere.\n")).Conflict);
    }

    [Fact]
    public void RefreshReloadsACleanEditorAndFlagsADirtyOne()
    {
        var shown = Snapshot(Utf8("# A\n"));
        Assert.Equal(ExternalRefresh.None, ExternalEditing.Refresh(shown, Snapshot(Utf8("# A\n")), dirty: true));
        Assert.Equal(ExternalRefresh.Reload, ExternalEditing.Refresh(shown, Snapshot(Utf8("# B\n")), dirty: false));
        Assert.Equal(ExternalRefresh.Conflict, ExternalEditing.Refresh(shown, Snapshot(Utf8("# B\n")), dirty: true));
    }

    [Fact]
    public void ExportKeepsTheByteOrderMarkAndVerifiesTheCopy()
    {
        var original = Path.Combine(_root, "Plan.md");
        File.WriteAllBytes(original, [.. Bom, .. Utf8("# Plan\n")]);
        var draft = ExternalDraft.Create(Id, "Plan.md", File.ReadAllBytes(original), "# Plan\nDraft.\n");
        var bytes = ExternalEditing.Encoded(draft);
        Assert.Equal([.. Bom, .. Utf8("# Plan\nDraft.\n")], bytes);
        Assert.Equal(bytes, Snapshot(File.ReadAllBytes(original)).Encoded("# Plan\nDraft.\n"));
        var target = Path.Combine(_root, "Exports", "Plan (draft).md");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        ExternalDraftExport.Create(bytes, target, original, Path.Combine(_root, "Private"));
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.True(ExternalDraftExport.Matches(target, bytes));
        File.WriteAllText(target, "changed");
        Assert.False(ExternalDraftExport.Matches(target, bytes));
    }

    [Fact]
    public void ExportRefusesTheOriginalItsAliasesAndTheRecoveryFolder()
    {
        var original = Path.Combine(_root, "Plan.md");
        File.WriteAllText(original, "# Plan\n");
        var store = Path.Combine(_root, "Private");
        Directory.CreateDirectory(Path.Combine(store, "Drafts"));
        var bytes = Utf8("# Draft\n");
        Assert.Equal(ExternalDraftExport.Protected, Assert.Throws<NoteOperationException>(() => ExternalDraftExport.Create(bytes, original, original, store)).Message);
        Assert.Equal(ExternalDraftExport.Protected, Assert.Throws<NoteOperationException>(() => ExternalDraftExport.Create(bytes, Path.Combine(_root, ".", "PLAN.md"), original, store)).Message);
        Assert.Equal(ExternalDraftExport.Protected, Assert.Throws<NoteOperationException>(() => ExternalDraftExport.Create(bytes, Path.Combine(store, "Drafts", "x.md"), original, store)).Message);
        // A hard link to the original is the same file.
        var link = Path.Combine(_root, "Alias.md");
        if (CreateHardLink(link, original))
        {
            Assert.Equal(ExternalDraftExport.Alias, Assert.Throws<NoteOperationException>(() => ExternalDraftExport.Create(bytes, link, original, store)).Message);
        }
        Assert.Equal("# Plan\n", File.ReadAllText(original));
    }

    private static bool CreateHardLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            process.WaitForExit();
            return File.Exists(link);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
