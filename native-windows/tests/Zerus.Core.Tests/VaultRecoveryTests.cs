using System.Text;

namespace Zerus.Core.Tests;

/// <summary>Ports native-ios/Tests/NativeVaultTests.swift
/// testRecoveryReviewRejectsStaleFilesAndRetainsEveryReviewedVersion; the
/// expected bytes follow VaultTransaction.swift <c>resolveRecovery</c>
/// (<c>JSONEncoder</c> of VaultRecoveryArchive and VaultTransactionRecord).</summary>
public sealed class VaultRecoveryTests : IDisposable
{
    private const string Journal = ".zerus/native-transactions/conflicted.json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-recovery-{Guid.CreateVersion7()}");

    public VaultRecoveryTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private byte[] Data(string relative) => File.ReadAllBytes(Full(relative));

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static readonly byte[] Original = Utf8("# A\r\nOriginal **text**.\r\n");
    private static readonly byte[] Intended = Utf8("# A\r\nIntended text.\r\n");
    private static readonly byte[] Outside = Utf8("# A\r\nOutside edit.\r\n");
    private static readonly byte[] Later = Utf8("# A\r\nEven newer outside edit.\r\n");
    private static readonly byte[] Binary = [0, 255, 4, 8];
    private static readonly byte[] Created = Utf8("# Created\nKept.");

    private static byte[] Record() => Utf8(
        "{\"version\":1,\"committed\":false,\"changes\":["
        + "{\"path\":\"A.md\",\"before\":\"" + Convert.ToBase64String(Original) + "\",\"after\":\"" + Convert.ToBase64String(Intended) + "\"},"
        + "{\"path\":\"assets/file.bin\",\"before\":\"" + Convert.ToBase64String(Binary) + "\",\"after\":null},"
        + "{\"path\":\"Created.md\",\"before\":null,\"after\":\"" + Convert.ToBase64String(Created) + "\"}]}");

    private VaultRecoveryReview Conflicted(byte[] journal)
    {
        Disk("A.md", Outside);
        Disk("assets/file.bin", Binary);
        Disk("Created.md", Created);
        Disk(Journal, journal);
        return Assert.Throws<VaultRecoveryRequiredException>(() => FolderOperations.Recover(_root)).Review;
    }

    private static readonly Dictionary<string, VaultRecoveryChoice> Choices = new(StringComparer.Ordinal)
    {
        ["A.md"] = VaultRecoveryChoice.Original,
        ["assets/file.bin"] = VaultRecoveryChoice.Intended,
        ["Created.md"] = VaultRecoveryChoice.Current,
    };

    [Fact]
    public void AConflictOpensAReviewWithEveryVersionAndChangesNothing()
    {
        var journal = Record();
        var error = Assert.Throws<VaultRecoveryRequiredException>(() =>
        {
            Disk("A.md", Outside);
            Disk("assets/file.bin", Binary);
            Disk("Created.md", Created);
            Disk(Journal, journal);
            FolderOperations.Recover(_root);
        });
        Assert.Equal("A pending change conflicts with an outside edit to A.md. Review the saved versions before reopening this vault.", error.Message);
        var review = error.Review;
        Assert.Equal(Journal, review.JournalPath);
        Assert.Equal(journal, review.JournalBytes);
        Assert.Equal(["A.md", "assets/file.bin", "Created.md"], review.Files.Select(file => file.Path));
        Assert.Equal(Outside, review.Files[0].Current);
        Assert.True(review.Files[0].OutsideChange);
        Assert.False(review.Files[1].OutsideChange);
        Assert.Null(review.Files[1].Intended);
        Assert.Null(review.Files[2].Original);
        Assert.Equal(Outside, Data("A.md"));
        Assert.Equal(journal, Data(Journal));
        Assert.Equal(2, VaultRecovery.ChangedCount(review, Choices));
        Assert.Equal(0, VaultRecovery.ChangedCount(review, review.Files.ToDictionary(file => file.Path, _ => VaultRecoveryChoice.Current)));
        Assert.Equal("Keep current", VaultRecovery.Label(VaultRecoveryChoice.Current));
        Assert.Equal("Use original", VaultRecovery.Label(VaultRecoveryChoice.Original));
        Assert.Equal("Use intended", VaultRecovery.Label(VaultRecoveryChoice.Intended));
    }

    [Fact]
    public void ResolvingRejectsStaleFilesAndRetainsEveryReviewedVersion()
    {
        var journal = Record();
        var review = Conflicted(journal);
        // A file that changed after the review is refused; nothing is written.
        Disk("A.md", Later);
        var stale = Assert.Throws<NoteOperationException>(() => VaultRecovery.Resolve(_root, review, Choices));
        Assert.Equal("A.md changed since this review. Refresh it before applying your choices; no files were changed.", stale.Message);
        Assert.Equal(Binary, Data("assets/file.bin"));
        Assert.Equal(journal, Data(Journal));
        Assert.Empty(VaultRecovery.Copies(_root));

        // Semantically identical JSON still has new bytes and invalidates the exact review.
        review = Assert.Throws<VaultRecoveryRequiredException>(() => FolderOperations.Recover(_root)).Review;
        Assert.Equal(Later, review.Files[0].Current);
        var updated = journal.Concat(Utf8("\n")).ToArray();
        Disk(Journal, updated);
        Assert.Equal("The pending change was updated. Refresh this review before applying your choices.",
            Assert.Throws<NoteOperationException>(() => VaultRecovery.Resolve(_root, review, Choices)).Message);
        Assert.Empty(VaultRecovery.Copies(_root));

        // Every file needs a choice.
        review = Assert.Throws<VaultRecoveryRequiredException>(() => FolderOperations.Recover(_root)).Review;
        Assert.Equal("Review every affected file before applying recovery.",
            Assert.Throws<NoteOperationException>(() => VaultRecovery.Resolve(_root, review, new Dictionary<string, VaultRecoveryChoice> { ["A.md"] = VaultRecoveryChoice.Original })).Message);

        var created = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero).AddMilliseconds(250);
        var id = Guid.Parse("0F8FAD5B-D9CB-469F-A165-70867728950E");
        var path = VaultRecovery.Resolve(_root, review, Choices, created, id);
        Assert.Equal(".zerus/native-recovery/0f8fad5b-d9cb-469f-a165-70867728950e.json", path);
        Assert.Equal(Original, Data("A.md"));
        Assert.Equal(Created, Data("Created.md"));
        Assert.False(File.Exists(Full("assets/file.bin")));
        Assert.False(File.Exists(Full(Journal)));
        Assert.Equal(0, FolderOperations.Recover(_root).Transactions);

        // The archive: declaration order, seconds since 2001, base64, absent versions omitted.
        static string B(byte[] bytes) => Convert.ToBase64String(bytes);
        var expected = "{\"version\":1,\"created\":817984800.25,\"journalPath\":\".zerus\\/native-transactions\\/conflicted.json\","
            + "\"journalBytes\":\"" + B(updated) + "\",\"files\":["
            + "{\"path\":\"A.md\",\"original\":\"" + B(Original) + "\",\"intended\":\"" + B(Intended) + "\",\"current\":\"" + B(Later) + "\"},"
            + "{\"path\":\"assets\\/file.bin\",\"original\":\"" + B(Binary) + "\",\"current\":\"" + B(Binary) + "\"},"
            + "{\"path\":\"Created.md\",\"intended\":\"" + B(Created) + "\",\"current\":\"" + B(Created) + "\"}],"
            + "\"choices\":{\"A.md\":\"original\",\"assets\\/file.bin\":\"intended\",\"Created.md\":\"current\"}}";
        Assert.Equal(expected, Encoding.UTF8.GetString(Data(path)));

        var copy = Assert.Single(VaultRecovery.Copies(_root));
        Assert.Equal(path, copy.Path);
        var archive = VaultRecovery.ReadCopy(_root, path);
        Assert.Equal(created, archive.Created);
        Assert.Equal(Later, archive.Files[0].Current);
        Assert.Equal(Original, archive.Files[0].Original);
        Assert.Equal(Intended, archive.Files[0].Intended);
        Assert.Equal(Binary, archive.Files[1].Current);
        Assert.Equal(VaultRecoveryChoice.Intended, archive.Choices["assets/file.bin"]);
        Assert.Throws<NoteOperationException>(() => VaultRecovery.ReadCopy(_root, "A.md"));
    }

    [Fact]
    public void UnsavedEditorDraftsAreKeptInTheRecoveryCopyAfterTheChoices()
    {
        var review = Conflicted(Record());
        var drafts = new[]
        {
            new VaultRecoveryDraft("A.md", Utf8("# A\n\nUnsaved words\n")),
            new VaultRecoveryDraft("Notes/Plan é.md", Utf8("# Plan\n")),
        };
        var created = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var path = VaultRecovery.Resolve(_root, review, Choices, created, Guid.Parse("1F8FAD5B-D9CB-469F-A165-70867728950E"), drafts);
        static string B(byte[] bytes) => Convert.ToBase64String(bytes);
        var text = Encoding.UTF8.GetString(Data(path));
        // Swift JSONEncoder: drafts follow choices, each {path, data}; the
        // drafts never change the chosen files.
        Assert.EndsWith(
            "\"choices\":{\"A.md\":\"original\",\"assets\\/file.bin\":\"intended\",\"Created.md\":\"current\"},"
            + "\"drafts\":[{\"path\":\"A.md\",\"data\":\"" + B(drafts[0].Data) + "\"},{\"path\":\"Notes\\/Plan é.md\",\"data\":\"" + B(drafts[1].Data) + "\"}]}",
            text, StringComparison.Ordinal);
        Assert.StartsWith("{\"version\":1,\"created\":817984800,", text, StringComparison.Ordinal);
        Assert.Equal(Original, Data("A.md"));
        var archive = VaultRecovery.ReadCopy(_root, path);
        Assert.Equal(["A.md", "Notes/Plan é.md"], archive.Drafts.Select(draft => draft.Path));
        Assert.Equal(drafts[0].Data, archive.Drafts[0].Data);

        // No drafts: the key is omitted (drafts.isEmpty ? nil : drafts).
        Assert.DoesNotContain("drafts", Encoding.UTF8.GetString(VaultRecovery.Archive(review, Choices, created, [])), StringComparison.Ordinal);

        // A newer archive format is refused, not misread.
        Disk(".zerus/native-recovery/newer.json", Utf8("{\"version\":2,\"created\":0,\"journalPath\":\"x\",\"journalBytes\":\"\",\"files\":[],\"choices\":{}}"));
        Assert.Equal("This recovery copy was made by a newer version of Zerus.",
            Assert.Throws<NoteOperationException>(() => VaultRecovery.ReadCopy(_root, ".zerus/native-recovery/newer.json")).Message);
    }

    [Fact]
    public void TheConfirmedChoicesAreRecordedAsAVersionTwoRecord()
    {
        var review = Conflicted(Record());
        var changes = review.Files.Select(file => new FileChange(file.Path, file.Current, file.DataFor(Choices[file.Path]))).ToList();
        static string B(byte[] bytes) => Convert.ToBase64String(bytes);
        Assert.Equal(
            "{\"version\":2,\"committed\":false,\"changes\":["
            + "{\"path\":\"A.md\",\"before\":\"" + B(Outside) + "\",\"after\":\"" + B(Original) + "\"},"
            + "{\"path\":\"assets\\/file.bin\",\"before\":\"" + B(Binary) + "\"},"
            + "{\"path\":\"Created.md\",\"before\":\"" + B(Created) + "\",\"after\":\"" + B(Created) + "\"}],\"finishRecovery\":true}",
            Encoding.UTF8.GetString(VaultTransaction.Record(committed: false, changes, finishRecovery: true)));

        // Interrupted after writing that record: reopening resumes the choices.
        Disk(Journal, VaultTransaction.Record(committed: false, changes, finishRecovery: true));
        Assert.Equal(1, FolderOperations.Recover(_root).Transactions);
        Assert.Equal(Original, Data("A.md"));
        Assert.False(File.Exists(Full("assets/file.bin")));
        Assert.False(File.Exists(Full(Journal)));
    }

    [Fact]
    public void TextPreviewsStopAtBinaryDataAndNeverSplitACharacter()
    {
        Assert.Equal("# A", VaultRecovery.TextPreview(Utf8("# A")));
        Assert.Null(VaultRecovery.TextPreview(Binary));
        var accented = Utf8("aé");
        Assert.Equal("a", VaultRecovery.TextPreview(accented, limit: 2));
        Assert.Equal("4 bytes", VaultRecovery.Size(4));
        Assert.Equal("2 KB", VaultRecovery.Size(2048));
    }
}
