using System.Diagnostics;
using System.Text;

namespace Zerus.Core.Tests;

/// <summary>Ports native-ios/Tests/NativeFolderTests.swift,
/// NativeFolderRenameTests.swift and NativeFolderTrashTests.swift. Expected
/// bytes follow NativeFolderRename.swift, NativeFolderTrash.swift,
/// VaultTransaction.swift and native-macos MacFolderMetadata.swift.</summary>
public sealed class FolderOperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-folders-{Guid.CreateVersion7()}");
    private int _ids;

    public FolderOperationsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var entry in new DirectoryInfo(_root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry is DirectoryInfo link)
            {
                link.Delete();
            }
        }
        Directory.Delete(_root, recursive: true);
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Text(string relative, string text) => Disk(relative, Encoding.UTF8.GetBytes(text));

    private byte[] Data(string relative) => File.ReadAllBytes(Full(relative));

    private string Read(string relative) => Encoding.UTF8.GetString(Data(relative));

    private bool Exists(string relative) => File.Exists(Full(relative)) || Directory.Exists(Full(relative));

    private string NextId() => $"new-id-{++_ids}";

    private FolderRenamePlan Prepare(string source, string destination) =>
        FolderOperations.PrepareRename(_root, source, destination, NextId, Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"));

    private void Junction(string link, string target)
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", Full(link), Full(target)]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void Refused(Action action) => Assert.Throws<NoteOperationException>(action);

    private string[] Remaining(string folder) =>
        Directory.Exists(Full(folder)) ? Directory.GetFileSystemEntries(Full(folder)) : [];

    // ---- NativeFolderTests ----

    [Fact]
    public void EmptyNestedFoldersAreCreatedAndInvalidOccupiedOrLinkedPathsAreRefused()
    {
        FolderOperations.Create(_root, "Projects/Empty");
        Assert.True(Directory.Exists(Full("Projects/Empty")));
        Assert.Empty(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        foreach (var path in new[] { "../Outside", ".zerus/Secret", "assets/Hidden", "Projects//Bad", "Projects/Empty", "projects/empty", "Projects/Bad:name", "Projects/Bad\nname", "Projects/Bad?", "Projects/Trailing.", "Projects/CON", "1/2/3/4/5/6/7/8/9" })
        {
            Refused(() => FolderOperations.Create(_root, path));
        }
        Directory.CreateDirectory(Full("Inside target"));
        Junction("Inside link", "Inside target");
        Refused(() => FolderOperations.Create(_root, "Inside link/New"));
        Assert.False(Exists("Inside target/New"));
        FolderOperations.Create(_root, "  Spaced/Child  ");
        Assert.True(Directory.Exists(Full("Spaced/Child")));
    }

    // ---- NativeFolderRenameTests ----

    [Fact]
    public void ReviewedWholeFolderRenamePreservesOpaqueFilesAndRebasesLinksRelationsDocumentsTasksAndMetadata()
    {
        var source = "---\r\nzerus-id: a\r\nForeign: keep\r\n---\r\n# A\r\n\r\n![Plot](./assets/p.png \"Caption\")\r\n[Shared](../Shared/report.pdf#page=2)\r\n`Work/A.md`\r\n```md\r\n[Literal](Work/A.md)\r\n```\r\n";
        Text("Work/A.md", source);
        Text("Work/B.md", "# Legacy B\n\nKeep this body.\n");
        Text("Outside.md", "---\nzerus-id: outside\n---\n# Outside\n\n[[Work/B.md|Legacy label]]\n[Plot](Work/assets/p.png)\n");
        Text("Projects/P.md", "---\nzerus-id: project\nRelated: [\"Work/A.md\"]\n---\n# Project\nOriginal body.\n");
        Text("Document.md", "---\nzerus-id: document\nzerus-file-id: document\nzerus-file-name: report.pdf\nzerus-file-kind: vault\nzerus-file-path: Work/report.pdf\nzerus-attachments: ['{\"id\":\"backup\",\"name\":\"backup\",\"kind\":\"vault\",\"path\":\"Work/report.pdf\",\"future\":42}']\n---\n# Document\n");
        var old = "---\nzerus-id: old\n---\n# Old\n![Plot](./assets/p.png)\n";
        Text(".trash/Work/Old.md", old);
        byte[] binary = [0, 1, 2, 255, 4];
        Disk("Work/assets/p.png", binary);
        Text("Work/report.pdf", "PDF original bytes");
        Text("Work/.foreign", "Opaque foreign file");
        Text("Shared/report.pdf", "Shared file remains");
        Directory.CreateDirectory(Full("Work/Empty/Child"));
        var schema = """{"Work":[{"name":"Owner","type":"text","foreign":42}],"Projects":[{"name":"Related","type":"relation","relationTypeKey":"Work","relationPairId":"pair","relationMultiple":true}],"metadata":{"keep":true}}""";
        Text(".zerus/properties.json", schema);
        foreach (var file in new[] { "type-icons.json", "views.json", "saved-views.json" })
        {
            Text(".zerus/" + file, """{"Work":{"future":"keep"},"Work/Empty":"tabler:Star","Other":[1,2]}""");
        }
        Text(".zerus/tasks.json", """{"future":{"keep":true},"tasks":[{"id":"task","title":"Task","linkedNoteIds":["Work/A.md","missing"]}]}""");
        Text(".zerus/note-defaults.json", "{\n  \"defaultFolder\" : \"Work/Empty\",\n  \"version\" : 1\n}");

        var plan = Prepare("Work", "Archive/Done");
        Assert.Equal(source, Read("Work/A.md"));
        Assert.Equal(schema, Read(".zerus/properties.json"));
        Assert.False(Exists("Archive/Done"));
        Assert.Equal([".trash/Archive/Done/Old.md", "Archive/Done/A.md", "Archive/Done/B.md", "Document.md", "Outside.md", "Projects/P.md"], plan.UpdatedNotes);
        Assert.Equal(3, plan.RewrittenLinks);

        FolderOperations.ApplyRename(_root, plan);

        Assert.False(Exists("Work"));
        Assert.Equal(source, Read("Archive/Done/A.md").Replace("../../Shared", "../Shared", StringComparison.Ordinal));
        Assert.Contains("[Shared](../../Shared/report.pdf#page=2)\r\n", Read("Archive/Done/A.md"), StringComparison.Ordinal);
        Assert.Equal("---\nzerus-id: \"new-id-1\"\n---\n# Legacy B\n\nKeep this body.\n", Read("Archive/Done/B.md"));
        Assert.Equal("---\nzerus-id: outside\n---\n# Outside\n\n[[zerus:new-id-1|Legacy label]]\n[Plot](./Archive/Done/assets/p.png)\n", Read("Outside.md"));
        Assert.Equal(binary, Data("Archive/Done/assets/p.png"));
        Assert.Equal("PDF original bytes", Read("Archive/Done/report.pdf"));
        Assert.Equal("Opaque foreign file", Read("Archive/Done/.foreign"));
        Assert.True(Directory.Exists(Full("Archive/Done/Empty/Child")));
        Assert.Equal("---\nzerus-id: project\nRelated: [\"zerus:a\"]\n---\n# Project\nOriginal body.\n", Read("Projects/P.md"));
        Assert.Equal("---\nzerus-id: document\nzerus-file-id: document\nzerus-file-name: report.pdf\nzerus-file-kind: vault\nzerus-file-path: \"Archive\\/Done\\/report.pdf\"\nzerus-attachments:\n  - \"{\\\"future\\\":42,\\\"id\\\":\\\"backup\\\",\\\"kind\\\":\\\"vault\\\",\\\"name\\\":\\\"backup\\\",\\\"path\\\":\\\"Archive\\/Done\\/report.pdf\\\"}\"\n---\n# Document\n", Read("Document.md"));
        Assert.Equal(old, Read(".trash/Archive/Done/Old.md"));
        Assert.False(Exists(".trash/Work/Old.md"));
        // MacFolderMetadata edits tokens in place.
        Assert.Equal("""{"Archive/Done":[{"name":"Owner","type":"text","foreign":42}],"Projects":[{"name":"Related","type":"relation","relationTypeKey":"Archive/Done","relationPairId":"pair","relationMultiple":true}],"metadata":{"keep":true}}""", Read(".zerus/properties.json"));
        foreach (var file in new[] { "type-icons.json", "views.json", "saved-views.json" })
        {
            Assert.Equal("""{"Archive/Done":{"future":"keep"},"Archive/Done/Empty":"tabler:Star","Other":[1,2]}""", Read(".zerus/" + file));
        }
        Assert.Equal("""{"future":{"keep":true},"tasks":[{"id":"task","linkedNoteIds":["a","missing"],"title":"Task"}]}""", Read(".zerus/tasks.json"));
        Assert.Equal("{\n  \"defaultFolder\" : \"Archive/Done/Empty\",\n  \"version\" : 1\n}", Read(".zerus/note-defaults.json"));
        Assert.Empty(Remaining(FolderOperations.RenameReceipts));
        Assert.Empty(Remaining(".zerus/native-transactions"));
    }

    [Fact]
    public void ReceiptAndJournalUseTheAppleRecordFormats()
    {
        Text("Work/A.md", "# A\n");
        Directory.CreateDirectory(Full("Work/Empty"));
        var plan = Prepare("Work", "Renamed");
        var receipt = Assert.Single(plan.Changes, change => change.Path.StartsWith(FolderOperations.RenameReceipts, StringComparison.Ordinal));
        Assert.Equal(".zerus/native-folder-renames/0f8fad5b-d9cb-469f-a165-70867728950e.json", receipt.Path);
        // A.md gains a zerus-id, so the receipt holds the hash of its new bytes.
        var a = Encoding.UTF8.GetBytes("---\nzerus-id: \"new-id-1\"\n---\n# A\n");
        Assert.Equal("{\"version\":1,\"source\":\"Work\",\"destination\":\"Renamed\",\"tree\":{\"files\":{\"A.md\":\"" + VaultTransaction.Sha256(a) + "\"},\"directories\":[\"\",\"Empty\"]}}", Encoding.UTF8.GetString(receipt.After!));
        var journal = VaultTransaction.Record(false, [new FileChange(".zerus/x/y.json", null, [1, 2]), new FileChange("A.md", [65], null)]);
        Assert.Equal("{\"version\":1,\"committed\":false,\"changes\":[{\"path\":\".zerus\\/x\\/y.json\",\"after\":\"AQI=\"},{\"path\":\"A.md\",\"before\":\"QQ==\"}]}", Encoding.UTF8.GetString(journal));
    }

    [Fact]
    public void ChangedTreesMetadataAndDestinationsRejectTheWholeReviewBeforeWrites()
    {
        Text("Work/A.md", "---\nzerus-id: a\n---\n# A\nKeep me.\n");
        Text(".zerus/type-icons.json", """{"Work":"tabler:Star"}""");
        var plan = Prepare("Work", "Renamed");
        Text("Work/New.bin", "Outside new file");
        Refused(() => FolderOperations.ApplyRename(_root, plan));
        Assert.False(Exists("Renamed"));
        File.Delete(Full("Work/New.bin"));
        Text(".zerus/type-icons.json", """{"Work":"📚","future":42}""");
        Refused(() => FolderOperations.ApplyRename(_root, plan));
        Assert.True(Exists("Work/A.md"));
        Assert.Equal("""{"Work":"📚","future":42}""", Read(".zerus/type-icons.json"));
        Assert.Empty(Remaining(".zerus/native-transactions"));
        Assert.Empty(Remaining(FolderOperations.RenameReceipts));
        Directory.CreateDirectory(Full("Renamed"));
        foreach (var destination in new[] { "Renamed", "Work/Sub", "../Outside", ".zerus/Bad", "work", "WORK/Sub", "Bad|Name" })
        {
            Refused(() => Prepare("Work", destination));
        }
        Refused(() => Prepare("work", "Other"));
        Junction("Work/Link", "Renamed");
        Refused(() => Prepare("Work", "Other"));
    }

    [Fact]
    public void MetadataCollisionsAndUnsupportedJsonAreRefused()
    {
        Text("Work/A.md", "# A\n");
        Text(".zerus/views.json", """{"Work":{},"renamed":{}}""");
        Refused(() => Prepare("Work", "Renamed"));
        Text(".zerus/views.json", """{"Work":{},}""");
        Refused(() => Prepare("Work", "Renamed"));
        Text(".zerus/views.json", "{}");
        Text(".zerus/tasks.json", """{"tasks":[{"linkedNoteIds":["Work/A.md"],"estimate":0.1}]}""");
        Refused(() => Prepare("Work", "Renamed"));
        Assert.Equal("# A\n", Read("Work/A.md"));
    }

    [Fact]
    public void ColdRecoveryFinishesACommittedReceiptAndPreservesOutsideEditsWhileBlocked()
    {
        Text("Work/A.md", "---\nzerus-id: a\n---\n# A\nOriginal\n");
        Directory.CreateDirectory(Full("Work/Empty"));
        var plan = Prepare("Work", "Renamed");
        // Commit the planner's changes, then stop before the directory phase.
        VaultTransaction.Apply(_root, plan.Changes);
        Assert.True(Exists("Work"));
        Assert.False(Exists("Renamed"));
        var reviewed = Data("Work/A.md");
        Text("Work/A.md", "# Outside edit must survive");
        Refused(() => FolderOperations.Recover(_root));
        Assert.Equal("# Outside edit must survive", Read("Work/A.md"));
        Refused(() => FolderOperations.Trash(_root, "Work"));
        Disk("Work/A.md", reviewed);
        var recovery = FolderOperations.Recover(_root);
        Assert.Equal([("Work", "Renamed")], recovery.Renames);
        Assert.True(Directory.Exists(Full("Renamed/Empty")));
        Assert.True(Exists("Renamed/A.md"));

        var next = FolderOperations.PrepareRename(_root, "Renamed", "Done");
        VaultTransaction.Apply(_root, next.Changes);
        Directory.Move(Full("Renamed"), Full("Done"));
        FolderOperations.Recover(_root);
        Assert.True(Directory.Exists(Full("Done/Empty")));
        Assert.Empty(Remaining(FolderOperations.RenameReceipts));
    }

    [Fact]
    public void AppleJournalsRollBackUnlessAnOutsideEditConflicts()
    {
        Text("Note.md", "after");
        Text(".zerus/native-transactions/b.json", """{"changes":[{"path":"Note.md","before":"YmVmb3Jl","after":"YWZ0ZXI="},{"path":"New.md","after":"bmV3"}],"committed":false,"version":1}""");
        Assert.Equal(1, FolderOperations.Recover(_root).Transactions);
        Assert.Equal("before", Read("Note.md"));
        Assert.False(Exists("New.md"));
        Assert.Empty(Remaining(".zerus/native-transactions"));

        Text("Note.md", "outside");
        Text(".zerus/native-transactions/c.json", """{"changes":[{"path":"Note.md","before":"YmVmb3Jl","after":"YWZ0ZXI="}],"committed":false,"version":1}""");
        Assert.Equal("Note.md", Assert.Throws<VaultRecoveryRequiredException>(() => FolderOperations.Recover(_root)).Review.Files.Single().Path);
        Assert.Equal("outside", Read("Note.md"));
        Assert.True(Exists(".zerus/native-transactions/c.json"));

        // A confirmed recovery (version 2) resumes its chosen result.
        Text(".zerus/native-transactions/c.json", """{"changes":[{"path":"Note.md","before":"b3V0c2lkZQ==","after":"Y2hvc2Vu"}],"committed":false,"version":2,"finishRecovery":true}""");
        FolderOperations.Recover(_root);
        Assert.Equal("chosen", Read("Note.md"));

        Text(".zerus/native-transactions/d.json", """{"changes":[{"path":".zerus/native-recovery/x.json","after":"eA=="}],"committed":false,"version":1}""");
        Refused(() => FolderOperations.Recover(_root));
        Assert.True(Exists(".zerus/native-transactions/d.json"));
    }

    // ---- NativeFolderTrashTests ----

    [Fact]
    public void FolderTrashRetainsEveryByteEmptyDirectoryAndOwnedSettingsThenRestoresWithoutOverwritingUnrelatedChanges()
    {
        var note = Encoding.UTF8.GetBytes("﻿---\r\nzerus-id: a\r\nForeign: keep\r\n---\r\n# A\r\n![Plot](assets/p.png)\r\n");
        byte[] image = [0, 1, 255, 4, 0];
        Disk("Work/Sub/A.md", note);
        Disk("Work/Sub/assets/p.png", image);
        Text("Work/.foreign", "opaque bytes");
        Text("Outside.md", "---\nzerus-id: outside\n---\n# Outside\n[[Work/Sub/A.md|Kept reference]]\n");
        Text(".trash/Work/Old.md", "# Already deleted\n");
        Directory.CreateDirectory(Full("Work/Empty/Child"));
        var schema = """{"Work":[{"name":"Owner","type":"text","foreign":42}],"Work/Sub":[],"Projects":[{"name":"Related","type":"relation","relationTypeKey":"Work"}],"future":{"keep":true}}""";
        Text(".zerus/properties.json", schema);
        foreach (var file in new[] { "type-icons.json", "views.json", "saved-views.json" })
        {
            Text(".zerus/" + file, """{"Work":{"future":"kept"},"Work/Sub":"tabler:Star","Other":[1,2]}""");
        }
        var outside = Data("Outside.md");
        var oldTrash = Data(".trash/Work/Old.md");

        var id = FolderOperations.Trash(_root, "Work");
        var files = FolderOperations.TrashArchives + "/" + id.ToString("D") + "/files";
        Assert.False(Exists("Work"));
        Assert.Equal(note, Data(files + "/Sub/A.md"));
        Assert.Equal(image, Data(files + "/Sub/assets/p.png"));
        Assert.True(Directory.Exists(Full(files + "/Empty/Child")));
        Assert.Equal("opaque bytes", Read(files + "/.foreign"));
        Assert.Equal(outside, Data("Outside.md"));
        Assert.Equal(oldTrash, Data(".trash/Work/Old.md"));
        Assert.Equal("""{"Projects":[{"name":"Related","type":"relation","relationTypeKey":"Work"}],"future":{"keep":true}}""", Read(".zerus/properties.json"));
        Assert.Equal("""{"Other":[1,2]}""", Read(".zerus/views.json"));
        Assert.Empty(Remaining(FolderOperations.TrashPending));

        var entry = Assert.Single(FolderOperations.ListTrashed(_root).Entries);
        Assert.Equal(id, entry.Id);
        Assert.Equal(["Sub/A.md"], entry.Notes);
        Assert.Equal(3, entry.FileCount);

        // A damaged retained archive is listed as an issue; nothing else reads it.
        var recordPath = FolderOperations.TrashArchives + "/" + id.ToString("D") + "/record.json";
        var record = Data(recordPath);
        Text(recordPath, Read(recordPath).Replace("\"version\":1", "\"version\":999", StringComparison.Ordinal));
        var damaged = FolderOperations.ListTrashed(_root);
        Assert.Empty(damaged.Entries);
        Assert.Single(damaged.Issues);
        Disk(recordPath, record);

        // An unrelated settings edit made while the folder is deleted survives.
        Text(".zerus/type-icons.json", """{"Future":{"new":42},"Other":"📚"}""");
        FolderOperations.Restore(_root, id);
        Assert.Equal(note, Data("Work/Sub/A.md"));
        Assert.Equal(image, Data("Work/Sub/assets/p.png"));
        Assert.Equal("opaque bytes", Read("Work/.foreign"));
        Assert.True(Directory.Exists(Full("Work/Empty/Child")));
        Assert.Equal(schema, Read(".zerus/properties.json"));
        Assert.Equal("""{"Future":{"new":42},"Other":"📚","Work":{"future":"kept"},"Work/Sub":"tabler:Star"}""", Read(".zerus/type-icons.json"));
        Assert.False(Exists(recordPath));
        Assert.Equal(outside, Data("Outside.md"));
        Assert.Equal(oldTrash, Data(".trash/Work/Old.md"));
        Assert.Empty(FolderOperations.ListTrashed(_root).Entries);
    }

    [Fact]
    public void TrashRecordUsesTheAppleSortedKeyFormat()
    {
        Text("Work/A.md", "# A\n");
        Text(".zerus/type-icons.json", """{"Work":"tabler:Star","Other":"x"}""");
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        FolderOperations.Trash(_root, "Work", id, FolderTrashRecord.ReferenceDate.AddSeconds(786000000.5));
        var before = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"Work":"tabler:Star","Other":"x"}"""));
        var after = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"Other":"x"}"""));
        Assert.Equal("{\"deletedAt\":786000000.5,\"folder\":\"Work\",\"id\":\"0F8FAD5B-D9CB-469F-A165-70867728950E\",\"metadata\":[{\"after\":\"" + after + "\",\"before\":\"" + before + "\",\"path\":\".zerus\\/type-icons.json\"}],\"notes\":[\"A.md\"],\"phase\":\"trashed\",\"tree\":{\"directories\":[\"\"],\"files\":{\"A.md\":\"" + VaultTransaction.Sha256(Encoding.UTF8.GetBytes("# A\n")) + "\"}},\"version\":1}",
            Read(".zerus/native-folder-trash/0f8fad5b-d9cb-469f-a165-70867728950e/record.json"));
        var entry = Assert.Single(FolderOperations.ListTrashed(_root).Entries);
        Assert.Equal(FolderTrashRecord.ReferenceDate.AddSeconds(786000000.5), entry.DeletedAt);
    }

    [Fact]
    public void SettingsAJsonRoundTripWouldChangeGetAVersionTwoReceiptAndRestoreExactly()
    {
        // MacWorkspaceTests: "Older clients must not re-encode metadata requiring
        // exact Unicode/BOM preservation" — macOS writes version 2, Windows too.
        Text("Work/A.md", "# A\n");
        const string icons = "{\"Work\":\"tabler:Star\",\"Work/Child\":\"tabler:Star\",\"Other\":\"\uFEFFkeep\",\"Size\":1.50}";
        Text(".zerus/type-icons.json", icons);
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        FolderOperations.Trash(_root, "Work", id, FolderTrashRecord.ReferenceDate.AddSeconds(786000000.5));
        const string remaining = "{\"Other\":\"\uFEFFkeep\",\"Size\":1.50}";
        Assert.Equal(remaining, Read(".zerus/type-icons.json"));
        var before = Convert.ToBase64String(Encoding.UTF8.GetBytes(icons));
        var after = Convert.ToBase64String(Encoding.UTF8.GetBytes(remaining));
        Assert.Equal("{\"deletedAt\":786000000.5,\"folder\":\"Work\",\"id\":\"0F8FAD5B-D9CB-469F-A165-70867728950E\",\"metadata\":[{\"after\":\"" + after + "\",\"before\":\"" + before + "\",\"path\":\".zerus\\/type-icons.json\"}],\"notes\":[\"A.md\"],\"phase\":\"trashed\",\"tree\":{\"directories\":[\"\"],\"files\":{\"A.md\":\"" + VaultTransaction.Sha256(Encoding.UTF8.GetBytes("# A\n")) + "\"}},\"version\":2}",
            Read(".zerus/native-folder-trash/0f8fad5b-d9cb-469f-a165-70867728950e/record.json"));
        Assert.Single(FolderOperations.ListTrashed(_root).Entries);
        FolderOperations.Restore(_root, id);
        Assert.Equal("# A\n", Read("Work/A.md"));
        var restored = Read(".zerus/type-icons.json");
        Assert.True(new FolderMetadata(Encoding.UTF8.GetBytes(restored)).Equivalent(new FolderMetadata(Encoding.UTF8.GetBytes(icons))));
        Assert.Contains("\uFEFFkeep", restored, StringComparison.Ordinal);
        Assert.Contains("1.50", restored, StringComparison.Ordinal);
        Assert.Empty(FolderOperations.ListTrashed(_root).Entries);
    }

    [Fact]
    public void ConflictingRestorationAndPermanentCleanupPreserveOtherCopiesAndForeignEdits()
    {
        Text("Work/A.md", "# Original\n");
        Text(".zerus/type-icons.json", """{"Work":"tabler:Star","Other":"📚"}""");
        var first = FolderOperations.Trash(_root, "Work");
        var files = FolderOperations.TrashArchives + "/" + first.ToString("D") + "/files";
        Text("Work/A.md", "# New active folder\n");
        Refused(() => FolderOperations.Restore(_root, first));
        Assert.Equal("# New active folder\n", Read("Work/A.md"));
        Text(files + "/A.md", "outside edit to deleted file");
        Refused(() => FolderOperations.Purge(_root, first));
        Assert.Equal("outside edit to deleted file", Read(files + "/A.md"));
        Text(files + "/A.md", "# Original\n");
        FolderOperations.Purge(_root, first);
        Assert.False(Exists(files));
        Assert.False(Exists(FolderOperations.TrashArchives + "/" + first.ToString("D") + "/record.json"));
        Assert.Equal("# New active folder\n", Read("Work/A.md"));
        Assert.Equal("""{"Other":"📚"}""", Read(".zerus/type-icons.json"));

        // A second deletion of the same folder has its own archive.
        var second = FolderOperations.Trash(_root, "Work");
        Assert.NotEqual(first, second);
        Text(".zerus/type-icons.json", """{"Work":"tabler:Heart","Other":"📚"}""");
        // This archive owns no icon, so a newly created setting is left alone.
        FolderOperations.Restore(_root, second);
        Assert.Equal("""{"Work":"tabler:Heart","Other":"📚"}""", Read(".zerus/type-icons.json"));
        var third = FolderOperations.Trash(_root, "Work");
        Text(".zerus/type-icons.json", """{"Work":"tabler:Folder","Other":"📚"}""");
        Refused(() => FolderOperations.Restore(_root, third));
        Assert.False(Exists("Work"));
        Assert.True(Exists(FolderOperations.TrashArchives + "/" + third.ToString("D") + "/record.json"));
        Assert.Equal("""{"Work":"tabler:Folder","Other":"📚"}""", Read(".zerus/type-icons.json"));
    }

    [Fact]
    public void ColdRecoveryCompletesMoveAndRestoreReceiptsAndResumesOnlyReviewedPermanentRemoval()
    {
        Text("Work/A.md", "# A\n");
        Text("Work/asset.bin", "binary bytes");
        Directory.CreateDirectory(Full("Work/Empty"));
        var id = FolderOperations.Trash(_root, "Work", Guid.NewGuid(), DateTimeOffset.UtcNow, finish: false);
        var pending = FolderOperations.TrashPending + "/" + id.ToString("D") + ".json";
        var files = FolderOperations.TrashArchives + "/" + id.ToString("D") + "/files";
        Text("Work/A.md", "outside edit");
        Refused(() => FolderOperations.Recover(_root));
        Assert.Equal("outside edit", Read("Work/A.md"));
        Assert.True(Exists(pending));
        Text("Work/A.md", "# A\n");
        Assert.Equal(1, FolderOperations.Recover(_root).TrashOperations);
        Assert.False(Exists("Work"));
        Assert.Equal(id, Assert.Single(FolderOperations.ListTrashed(_root).Entries).Id);

        FolderOperations.Finish(_root, id, purge: false, finish: false);
        // Simulate termination after the directory move but before record retirement.
        Directory.Move(Full(files), Full("Work"));
        FolderOperations.Recover(_root);
        Assert.True(Directory.Exists(Full("Work/Empty")));
        Assert.Equal("# A\n", Read("Work/A.md"));
        Assert.False(Exists(FolderOperations.TrashArchives + "/" + id.ToString("D") + "/record.json"));

        var next = FolderOperations.Trash(_root, "Work");
        var nextFiles = FolderOperations.TrashArchives + "/" + next.ToString("D") + "/files";
        FolderOperations.Finish(_root, next, purge: true, finish: false);
        File.Delete(Full(nextFiles + "/A.md"));
        Text(nextFiles + "/asset.bin", "outside replacement");
        Refused(() => FolderOperations.Recover(_root));
        Assert.Equal("outside replacement", Read(nextFiles + "/asset.bin"));
        Text(nextFiles + "/asset.bin", "binary bytes");
        FolderOperations.Recover(_root);
        Assert.False(Exists(nextFiles));
        Assert.False(Exists(FolderOperations.TrashArchives + "/" + next.ToString("D") + "/record.json"));
        Assert.Empty(Remaining(FolderOperations.TrashPending));
    }

    [Fact]
    public void ApplePendingTrashRecordsAreFinished()
    {
        // As JSONEncoder(.sortedKeys) writes on a Mac: upper-case id, escaped
        // slashes, a full-precision date; settings already removed by its transaction.
        Text("Work/A.md", "# A\n");
        Text(".zerus/type-icons.json", """{"Other":"x"}""");
        var hash = VaultTransaction.Sha256(Encoding.UTF8.GetBytes("# A\n"));
        var before = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"Work":"tabler:Star","Other":"x"}"""));
        var after = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"Other":"x"}"""));
        Text(".zerus/native-folder-trash-pending/6f9619ff-8b86-d011-b42d-00c04fc964ff.json",
            "{\"deletedAt\":786123456.78900003,\"folder\":\"Work\",\"id\":\"6F9619FF-8B86-D011-B42D-00C04FC964FF\",\"metadata\":[{\"after\":\"" + after + "\",\"before\":\"" + before + "\",\"path\":\".zerus\\/type-icons.json\"}],\"notes\":[\"A.md\"],\"phase\":\"movingToTrash\",\"tree\":{\"directories\":[\"\"],\"files\":{\"A.md\":\"" + hash + "\"}},\"version\":1}");
        FolderOperations.Recover(_root);
        Assert.False(Exists("Work"));
        var entry = Assert.Single(FolderOperations.ListTrashed(_root).Entries);
        Assert.Equal("Work", entry.Folder);
        FolderOperations.Restore(_root, entry.Id);
        Assert.Equal("# A\n", Read("Work/A.md"));
        // Unchanged since the deletion: the original bytes come back exactly.
        Assert.Equal("""{"Work":"tabler:Star","Other":"x"}""", Read(".zerus/type-icons.json"));
    }

    [Fact]
    public void TrashClearsADefaultNoteFolderInsideTheFolderAndKeepsNonPortableSettingsInAVersionTwoRecord()
    {
        Text("Work/Sub/A.md", "# A\n");
        Text(".zerus/note-defaults.json", "{\n  \"defaultFolder\" : \"Work/Sub\",\n  \"version\" : 1\n}");
        FolderOperations.Trash(_root, "Work");
        Assert.Equal("{\n  \"version\" : 1\n}", Read(".zerus/note-defaults.json"));

        Text("Other/B.md", "# B\n");
        Text(".zerus/views.json", """{"Other":{"width":1.5}}""");
        var other = FolderOperations.Trash(_root, "Other");
        Assert.False(Exists("Other/B.md"));
        Assert.Contains("\"version\":2}", Read(FolderOperations.TrashArchives + "/" + other.ToString("D") + "/record.json"), StringComparison.Ordinal);
        FolderOperations.Restore(_root, other);
        Assert.Equal("""{"Other":{"width":1.5}}""", Read(".zerus/views.json"));
        Refused(() => FolderOperations.Trash(_root, "Missing"));
        Refused(() => FolderOperations.Trash(_root, "other"));
    }

    // ---- MacFolderMetadata ----

    [Fact]
    public void FolderMetadataEditsTokensInPlace()
    {
        var bytes = Encoding.UTF8.GetBytes("{\n  \"A\" : 1,\n  \"Work\" : [ 2 ],\n  \"Work/Sub\" : {},\n  \"Z\" : 3\n}");
        var metadata = new FolderMetadata(bytes);
        Assert.Equal("{\n  \"A\" : 1,\n  \"Z\" : 3\n}", Encoding.UTF8.GetString(metadata.Removing("Work")));
        Assert.Equal("{\n  \"A\" : 1,\n  \"Work\" : [ 2 ],\n  \"Work/Sub\" : {}\n}", Encoding.UTF8.GetString(metadata.Removing("Z")));
        Assert.Equal("{\n  \"Work\" : [ 2 ],\n  \"Work/Sub\" : {},\n  \"Z\" : 3\n}", Encoding.UTF8.GetString(metadata.Removing("A")));
        Assert.Equal("{\n  \"A\" : 1,\n  \"New \\\"Name\\\"/x\" : [ 2 ],\n  \"New \\\"Name\\\"/x/Sub\" : {},\n  \"Z\" : 3\n}", Encoding.UTF8.GetString(metadata.Renaming("Work", "New \"Name\"/x", relations: false)));
        Assert.Equal("{\"Work\":[ 2 ],\"Work/Sub\":{}}", Encoding.UTF8.GetString(new FolderMetadata("{}"u8.ToArray()).Restoring(new FolderMetadata(Encoding.UTF8.GetBytes("{\"Work\":[ 2 ],\"Work/Sub\":{}}")), "Work")));
        Assert.True(new FolderMetadata("{\"a\":1.50}"u8.ToArray()).Equivalent(new FolderMetadata("{\"a\":15e-1}"u8.ToArray())));
        Assert.False(new FolderMetadata("{\"a\":1}"u8.ToArray()).Equivalent(new FolderMetadata("{\"a\":2}"u8.ToArray())));
        Assert.True(new FolderMetadata("{\"a\":1.5}"u8.ToArray()).RequiresNewReceipt);
        Assert.False(new FolderMetadata(bytes).RequiresNewReceipt);
        Assert.Throws<NoteOperationException>(() => new FolderMetadata("[1]"u8.ToArray()));
        Assert.Throws<NoteOperationException>(() => new FolderMetadata("{\"a\":tru}"u8.ToArray()));
    }
}
