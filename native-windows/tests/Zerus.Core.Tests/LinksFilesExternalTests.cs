using System.Globalization;
using System.Text;
using Zerus.Core.Links;
using Zerus.Core.Links.External;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Tests;

/// <summary>
/// Saved links, the Files hub and external notes. Ports
/// native-ios/Tests/NativeSavedLinkTests.swift, native-macos/Tests/MacSavedLinkTests.swift,
/// NativeFileHubTests.swift and NativeExternalTransferTests.swift where they
/// exercise core behaviour; expected bytes follow NativeSavedLinks.swift,
/// NativeFileHubs.swift, NativeExternalTransfer.swift and NoteProperties.swift.
/// </summary>
public sealed class LinksFilesExternalTests : IDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), $"zerus-links-{Guid.CreateVersion7()}");
    private int _ids;

    public LinksFilesExternalTests() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_temporary, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_temporary, recursive: true);
    }

    private string Root => Path.Combine(_temporary, "Vault");

    private static string FullIn(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Full(string relative) => FullIn(Root, relative);

    private static void WriteIn(string root, string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FullIn(root, relative))!);
        File.WriteAllBytes(FullIn(root, relative), bytes);
    }

    private void Write(string relative, string text) => WriteIn(Root, relative, Encoding.UTF8.GetBytes(text));

    private string Read(string relative) => Encoding.UTF8.GetString(File.ReadAllBytes(Full(relative)));

    private string NextId() => $"00000000-0000-4000-8000-{++_ids:D12}";

    private static string Id(int number) => $"00000000-0000-4000-8000-{number:D12}";

    // ---- Web addresses (MacWebAddress / WHATWG) ----

    [Theory]
    [InlineData(" <HTTPS://WWW.Example.com:443/read?q=one#top> ", "https://www.example.com/read?q=one#top")]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("example.com/first", "https://example.com/first")]
    [InlineData("http://127.1/", "http://127.0.0.1/")]
    [InlineData("http://0x7f.1/", "http://127.0.0.1/")]
    [InlineData("https://example.test/a\\b", "https://example.test/a/b")]
    [InlineData("https://example.test/#{}", "https://example.test/#{}")]
    [InlineData("http://example.com:80/a/./b/../c", "http://example.com/a/c")]
    [InlineData("https://example.com:8443", "https://example.com:8443/")]
    [InlineData("https://Ex.com/a b?c d#e f", "https://ex.com/a%20b?c%20d#e%20f")]
    [InlineData("https://ex.com/é?q='x'", "https://ex.com/%C3%A9?q=%27x%27")]
    [InlineData("https://user:p@ss@ex.com/", "https://user:p%40ss@ex.com/")]
    [InlineData("https:ex.com", "https://ex.com/")]
    [InlineData("https://ex.com?x", "https://ex.com/?x")]
    [InlineData("https://ex.com/a/%2e%2E/b", "https://ex.com/b")]
    [InlineData("https://example.com/new?q=one&two=2", "https://example.com/new?q=one&two=2")]
    [InlineData("https://esab.sharepoint.com/:f:/s/Group/IgAa?e=kvO2fj", "https://esab.sharepoint.com/:f:/s/Group/IgAa?e=kvO2fj")]
    // IPv6 literals and percent-encoded ASCII hosts (WPT urltestdata, which WebURL passes).
    [InlineData("http://[::1]/", "http://[::1]/")]
    [InlineData("https://[0:0:0:0:0:0:0:1]:8080/x", "https://[::1]:8080/x")]
    [InlineData("http://[1:0::]", "http://[1::]/")]
    [InlineData("http://[::127.0.0.1]", "http://[::7f00:1]/")]
    [InlineData("http://[0:0:0:0:0:ffff:1.2.3.4]/", "http://[::ffff:102:304]/")]
    [InlineData("http://[2001:DB8:0:0:1:0:0:1]/", "http://[2001:db8::1:0:0:1]/")]
    [InlineData("http://[1:2:3:4:5:6:7:8]:80/", "http://[1:2:3:4:5:6:7:8]/")]
    [InlineData("http://%30%78%63%30%2e%30%32%35%30.01/", "http://192.168.0.1/")]
    [InlineData("https://ex%41mple.com/a", "https://example.com/a")]
    public void WebAddressesUseTheBrowserSerialization(string raw, string canonical) =>
        Assert.Equal(canonical, WebAddress.Canonical(raw));

    [Theory]
    [InlineData("")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///private/test")]
    [InlineData("data:text/html,hello")]
    [InlineData("https://")]
    [InlineData("https://example.com:65536/")]
    [InlineData("localhost:3000")]
    [InlineData("https://exa mple.com/")]
    [InlineData("http://256.256.256.256/")]
    [InlineData("http://[::1]x/")]
    [InlineData("http://[1:2]/")]
    [InlineData("http://[::1.2.3.]/")]
    [InlineData("http://[1::2::3]/")]
    [InlineData("http://[::1/")]
    [InlineData("http://ex%2525.com/")]
    [InlineData("http://[::1%25eth0]/")]
    public void InvalidWebAddressesAreRejected(string raw) => Assert.Null(WebAddress.Canonical(raw));

    [Theory]
    [InlineData("https://bücher.example/")]
    [InlineData("https://xn--bcher-kva.example/")]
    [InlineData("https://%C3%BC.example/")]
    [InlineData("https://ex.com/a^b")]
    public void AddressesNeedingIdnaOrUnsettledRulesAreRefused(string raw) =>
        Assert.Throws<NoteOperationException>(() => WebAddress.Canonical(raw));

    // ---- Saved links ----

    [Fact]
    public void CreationNormalizesDeduplicatesAndPreservesForeignIndexEntries()
    {
        Write(SavedLinks.IndexPath, "[\"future:entry\",\".zerus/links/../../outside.md\"]");
        var note = SavedLinks.Create(Root, " <HTTPS://WWW.Example.com:443/read?q=one#top> ", "", NextId);
        var id = Id(1);
        Assert.Equal(".zerus/links/" + id + ".md", note.Path);
        Assert.Equal(
            "---\nzerus-id: \"" + id + "\"\nzerus-link-id: \"" + id + "\"\nzerus-link-url: \"https:\\/\\/www.example.com\\/read?q=one#top\"\n---\n"
            + "# example.com\n\n<https://www.example.com/read?q=one#top>\n", note.Content);
        Assert.Equal(note.Content, Read(note.Path));
        Assert.Equal("example.com", note.Title);
        Assert.Equal(id, note.Link.Id);
        Assert.Equal("https://www.example.com/read?q=one#top", note.Link.Address);
        Assert.True(note.Unfiled);
        Assert.Equal("[\n  \"future:entry\",\n  \".zerus/links/../../outside.md\",\n  \".zerus/links/" + id + ".md\"\n]", Read(SavedLinks.IndexPath));

        var duplicate = SavedLinks.Create(Root, "https://www.example.com/read?q=one#top", "Do not replace its title", NextId);
        Assert.Equal(note.Path, duplicate.Path);
        Assert.Equal(note.Content, duplicate.Content);
        foreach (var invalid in new[] { "", "javascript:alert(1)", "file:///private/test", "data:text/html,hello", "https://", "https://example.com:65536/" })
        {
            Assert.Throws<NoteOperationException>(() => SavedLinks.Create(Root, invalid, "Invalid", NextId));
        }
        Assert.Single(SavedLinks.All(Root));
        Assert.Equal(["future:entry", ".zerus/links/../../outside.md", note.Path], SavedLinks.ReadIndex(Root));

        Write(SavedLinks.IndexPath, "{\"future\":true}");
        Assert.Throws<NoteOperationException>(() => SavedLinks.Create(Root, "another.example/new", "Blocked", NextId));
        Assert.Equal("{\"future\":true}", Read(SavedLinks.IndexPath));
        Assert.Single(SavedLinks.All(Root));
    }

    [Fact]
    public void TitlesAreCleanedAndAnEmptyIndexIsCreated()
    {
        var note = SavedLinks.Create(Root, "example.com/first", "  First\r\nlink \n", NextId);
        Assert.EndsWith("---\n# First link\n\n<https://example.com/first>\n", note.Content, StringComparison.Ordinal);
        Assert.Equal("[\n  \".zerus/links/" + Id(1) + ".md\"\n]", Read(SavedLinks.IndexPath));
        var trashed = SavedLinks.Trash(Root, note.Path, note.Content);
        Assert.Equal(".trash/" + note.Path, trashed);
        Assert.Equal("[\n\n]", Read(SavedLinks.IndexPath));
        Assert.Equal(note.Path, SavedLinks.Restore(Root, trashed, note.Content));
        Assert.Equal("[\n  \".zerus/links/" + Id(1) + ".md\"\n]", Read(SavedLinks.IndexPath));
        Assert.Equal(note.Content, Read(note.Path));
    }

    [Theory]
    [InlineData("http://127.0.0.1/", "http://127.1/")]
    [InlineData("http://127.0.0.1/", "http://0x7f.1/")]
    [InlineData("https://example.test/a/b", "https://example.test/a\\b")]
    [InlineData("https://example.test/#{}", "https://example.test/#{}")]
    public void BrowserEquivalentAddressesReuseTheExistingLinkAndRefuseDuplicateUpdates(string canonical, string alias)
    {
        var first = SavedLinks.Create(Root, canonical, "Original café", NextId);
        var other = SavedLinks.Create(Root, "https://other.example.test/", "Other", NextId);
        var index = Read(SavedLinks.IndexPath);
        Assert.Equal(canonical, first.Link.Address);
        var duplicate = SavedLinks.Create(Root, alias, "Must not replace the title", NextId);
        Assert.Equal(first.Path, duplicate.Path);
        Assert.Equal("Original café", duplicate.Title);
        var error = Assert.Throws<NoteOperationException>(() => SavedLinks.UpdateAddress(Root, other.Path, other.Content, alias));
        Assert.Contains("already saved", error.Message, StringComparison.Ordinal);
        Assert.Equal(index, Read(SavedLinks.IndexPath));
        Assert.Equal(first.Content, Read(first.Path));
        Assert.Equal(other.Content, Read(other.Path));
    }

    [Fact]
    public void AddressChangePreservesYamlCodeProseAndDefinitionsAndRejectsStaleNotes()
    {
        const string old = "https://example.com/old", next = "https://example.com/new?q=one&two=2";
        var created = SavedLinks.Create(Root, old, "My research 😀", NextId);
        var header = new AppleNote(created.Path, created.Content).Header;
        var foreignHeader = new AppleFrontmatter(header).Setting("Foreign", AppleValue.FromText("Keep this value"));
        var body = $"# My research 😀\n\n<{old}>\n\nSee [the source]({old}) for details.\n\n```md\n<{old}>\n```\n\n[ref]: {old} \"Keep definition\"\n\n[Read again][ref]\n\nOriginal **notes**.\n";
        var content = (foreignHeader + body).Replace("\n", "\r\n", StringComparison.Ordinal);
        Write(created.Path, content);
        var index = Read(SavedLinks.IndexPath);

        var saved = SavedLinks.UpdateAddress(Root, created.Path, content, next);
        var expectedBody = $"# My research 😀\n\n<{next}>\n\nSee [the source]({old}) for details.\n\n```md\n<{old}>\n```\n\n[ref]: {old} \"Keep definition\"\n\nOriginal **notes**.\n".Replace("\n", "\r\n", StringComparison.Ordinal);
        var expectedHeader = new AppleFrontmatter(foreignHeader.Replace("\n", "\r\n", StringComparison.Ordinal)).Setting("zerus-link-url", AppleValue.FromText(next));
        Assert.Equal(expectedHeader + expectedBody, saved);
        Assert.Contains("zerus-link-url: \"https:\\/\\/example.com\\/new?q=one&two=2\"\r\n", saved, StringComparison.Ordinal);
        Assert.Equal(saved, Read(created.Path));
        Assert.Equal(index, Read(SavedLinks.IndexPath));
        var history = History.NoteHistory.List(Root, created.Path);
        Assert.Contains(history.Versions, version => version.Content == content);
        Assert.Contains(history.Versions, version => version.Content == saved);

        var duplicate = SavedLinks.Create(Root, "https://duplicate.example/", "Other", NextId);
        Assert.Throws<NoteOperationException>(() => SavedLinks.UpdateAddress(Root, created.Path, saved, duplicate.Link.Address));
        Assert.Throws<NoteOperationException>(() => SavedLinks.UpdateAddress(Root, created.Path, content, "https://new.example/"));
        Assert.Equal(saved, Read(created.Path));
        Assert.Equal(saved, SavedLinks.UpdateAddress(Root, created.Path, saved, "HTTPS://EXAMPLE.COM/new?q=one&two=2"));
    }

    [Fact]
    public void TheManagedUrlCardRoundTripsEveryEditorBuffer()
    {
        const string address = "https://example.com/original";
        foreach (var typed in new[] { "# Original", "# Original\n", "# Original\n\nN", "# Original\n\nNotes", "No heading\nAnother line", "\n\n", "", "# Title\r\n\r\nNotes without a final newline" })
        {
            var with = SavedLinks.WithUrl(typed, address);
            Assert.Equal(typed, SavedLinks.WithoutUrl(with, address));
            Assert.Contains("<" + address + ">", with, StringComparison.Ordinal);
        }
        Assert.Equal("# Original\n\n<https://example.com/original>", SavedLinks.WithUrl("# Original", address));
        Assert.Equal("# Original\n<https://example.com/original>\n\n", SavedLinks.WithUrl("# Original\n", address));
        Assert.Equal("# Original\n\n<https://example.com/original>\n\nN", SavedLinks.WithUrl("# Original\n\nN", address));
        Assert.Equal("<https://example.com/original>\n\nNo heading\nAnother line", SavedLinks.WithUrl("No heading\nAnother line", address));
        Assert.Equal("# T\n\n<https://example.com/original>\n\nNotes\n", SavedLinks.WithUrl("# T\n\n[x](https://EXAMPLE.com/original)\n\nNotes\n", address));
    }

    [Fact]
    public void OnlyDocumentLevelLinkParagraphsAreRemoved()
    {
        const string address = "https://example.com/a";
        var kept = string.Join("\n",
            "# Title", "",
            "- <https://example.com/a>", "",
            "> <https://example.com/a>", "",
            "    <https://example.com/a>", "",
            "Text <https://example.com/a>", "",
            "<https://example.com/a>.", "",
            "![image](https://example.com/a)", "",
            "<https://example.com/a>", "===", "",
            "<https://example.com/b>", "");
        Assert.Equal(kept, SavedLinks.WithoutUrl(kept, address));
        Assert.Equal("# T\n\nEnd\n", SavedLinks.WithoutUrl("# T\n\nhttps://example.com/a\n\nEnd\n", address));
        Assert.Equal("# T\n\nEnd\n", SavedLinks.WithoutUrl("# T\n\n[A](<https://example.com/a> \"title\")\n\nEnd\n", address));
        Assert.Equal("# T\n\nEnd\n\n[a]: https://example.com/a\n", SavedLinks.WithoutUrl("# T\n\n[A][]\n\nEnd\n\n[a]: https://example.com/a\n", address));
        Assert.Throws<NoteOperationException>(() => SavedLinks.WithoutUrl("# T\n\n[A\\]](https://example.com/a)\n", address));
    }

    [Fact]
    public void FilingASavedLinkMaintainsTheIndexAndRejectsAChangedIndex()
    {
        var note = SavedLinks.Create(Root, "example.com/first", "First link", NextId);
        var other = SavedLinks.Create(Root, "example.com/second", "Second link", NextId);
        var plan = NoteMoves.PrepareMove(Root, Vault.Scan(Root), note.Path, "Work/First link.md");
        var index = Assert.Single(plan.Changes, change => change.Path == SavedLinks.IndexPath);
        Assert.NotEqual(index.Before, index.After);
        Assert.Contains("Keep this link in Saved links and update its shared index as it is filed into the vault.", plan.Summaries);
        var original = Read(SavedLinks.IndexPath);
        Write(SavedLinks.IndexPath, "[\"Changed externally\"]");
        Assert.Throws<NoteOperationException>(() => NoteMoves.Apply(Root, plan));
        Assert.True(File.Exists(Full(note.Path)));
        Assert.False(File.Exists(Full("Work/First link.md")));
        Write(SavedLinks.IndexPath, original);

        NoteMoves.Apply(Root, NoteMoves.PrepareMove(Root, Vault.Scan(Root), note.Path, "Work/First link.md"));
        Assert.Equal(note.Content, Read("Work/First link.md"));
        Assert.False(File.Exists(Full(note.Path)));
        Assert.Equal("[\n  \"" + other.Path + "\"\n]", Read(SavedLinks.IndexPath));
        var filed = Assert.Single(SavedLinks.All(Root), link => link.Path == "Work/First link.md");
        Assert.False(filed.Unfiled);
        Assert.Equal(note.Link, filed.Link);

        // Links in a saved link to a moved note keep the index as a read dependency.
        Write("Work/Target.md", "# Target\n");
        var linking = SavedLinks.UpdateAddress(Root, other.Path, other.Content, "example.com/third");
        Write(other.Path, linking + "\nSee [[Target]].\n");
        var move = NoteMoves.PrepareMove(Root, Vault.Scan(Root), "Work/Target.md", "Archive/Target.md");
        var dependency = Assert.Single(move.Changes, change => change.Path == SavedLinks.IndexPath);
        Assert.Equal(dependency.Before, dependency.After);
        NoteMoves.Apply(Root, move);
        Assert.Contains("[[zerus:", Read(other.Path), StringComparison.Ordinal);
        Assert.Equal("[\n  \"" + other.Path + "\"\n]", Read(SavedLinks.IndexPath));
    }

    [Fact]
    public void FolderRenamesRewriteSavedLinksWithTheIndex()
    {
        var link = SavedLinks.Create(Root, "example.com/x", "X", NextId);
        Write("Projects/Plan.md", "# Plan\n");
        Write(link.Path, link.Content + "\nSee [Plan](../../Projects/Plan.md)\n");
        var index = Read(SavedLinks.IndexPath);
        var plan = FolderOperations.PrepareRename(Root, "Projects", "Work");
        FolderOperations.ApplyRename(Root, plan);
        Assert.Contains("(../../Work/Plan.md)", Read(link.Path), StringComparison.Ordinal);
        Assert.Equal(index, Read(SavedLinks.IndexPath));
    }

    // ---- Files hub ----

    private string Source(string name = "Original report.txt", string text = "First document bytes")
    {
        var path = Path.Combine(_temporary, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void CopyCreatesAPortableFileNoteWithTheExactAppleBytes()
    {
        var file = Source();
        var plan = FileHubs.Prepare(Root, new FileHubRequest
        {
            Reference = new FileHub("file-id", "Original report.txt", FileHubKind.Local), Title = "Report context",
            Folder = FileHubs.Folder, SourcePath = file, Storage = FileStorage.Copy,
        }, NextId);
        Assert.False(File.Exists(Full(plan.NotePath)));
        FileHubs.Apply(Root, plan);
        var owned = ".zerus/attachments/" + Id(2) + "/Original report.txt";
        Assert.Equal(".zerus/files/Report context.md", plan.NotePath);
        Assert.Equal(
            "---\nzerus-id: " + Id(1) + "\nzerus-file-id: \"file-id\"\nzerus-file-name: \"Original report.txt\"\nzerus-file-kind: \"vault\"\n"
            + "zerus-file-path: \".zerus\\/attachments\\/" + Id(2) + "\\/Original report.txt\"\nzerus-file-managed: true\n---\n# Report context\n\n", Read(plan.NotePath));
        Assert.Equal("First document bytes", Read(owned));
        Assert.Equal(new FileHub("file-id", "Original report.txt", FileHubKind.Vault, owned, null, true), FileHub.From(plan.Content));
        var mappings = new FileMappings(Path.Combine(_temporary, "Device"), Root);
        Assert.Equal(Full(owned), mappings.Resolve(FileHub.From(plan.Content)!));
        Assert.False(File.Exists(mappings.StoragePath));
        Assert.Equal(plan.NotePath, FileHubs.FindExisting(Root, mappings, Full(owned))?.Path);
        Assert.Equal("# A\n\n\n[Original report.txt](.zerus/attachments/" + Id(2) + "/Original%20report.txt)\n", FileHub.From(plan.Content)!.PortableBody("# A\n"));

        // A second file note with the same title gets a free name.
        var second = FileHubs.Prepare(Root, new FileHubRequest { Reference = new FileHub("f2", "x.txt", FileHubKind.Local), Title = "Report context", SourcePath = file }, NextId);
        Assert.Equal(".zerus/files/Report context 2.md", second.NotePath);

        // Detach keeps the note's own text and the vault file.
        var detach = FileHubs.Prepare(Root, new FileHubRequest { NotePath = plan.NotePath, ExpectedContent = plan.Content, Original = FileHub.From(plan.Content) });
        FileHubs.Apply(Root, detach);
        Assert.Equal("---\nzerus-id: " + Id(1) + "\n---\n# Report context\n\n", Read(plan.NotePath));
        Assert.Equal("First document bytes", Read(owned));
        Assert.Equal("First document bytes", File.ReadAllText(file));
    }

    [Fact]
    public void BackupKeepsTheConnectionAndAFrozenListedCopy()
    {
        var file = Source();
        var plan = FileHubs.Prepare(Root, new FileHubRequest
        {
            Reference = new FileHub("conn", "Original report.txt", FileHubKind.Local), Title = "Connected document",
            Folder = "", SourcePath = file, Storage = FileStorage.Backup,
        }, NextId);
        FileHubs.Apply(Root, plan);
        var owned = ".zerus/attachments/" + Id(2) + "/Original report.txt";
        Assert.Equal("Connected document.md", plan.NotePath);
        Assert.Equal(
            "---\nzerus-id: " + Id(1) + "\nzerus-attachments:\n  - \"{\\\"id\\\":\\\"" + Id(3) + "\\\",\\\"kind\\\":\\\"vault\\\",\\\"managed\\\":true,\\\"name\\\":\\\"Original report.txt\\\",\\\"path\\\":\\\".zerus\\/attachments\\/" + Id(2) + "\\/Original report.txt\\\"}\"\n"
            + "zerus-file-id: \"conn\"\nzerus-file-name: \"Original report.txt\"\nzerus-file-kind: \"local\"\n---\n# Connected document\n\n\nBackup: [Original report.txt](zerus-attachment:" + Id(3) + ")\n",
            Read(plan.NotePath));
        Assert.Equal([new FileAttachment(Id(3), "Original report.txt", owned)], FileAttachment.All(plan.Content));
        var hub = FileHub.From(plan.Content)!;
        var mappings = new FileMappings(Path.Combine(_temporary, "Device"), Root);
        Assert.Throws<NoteOperationException>(() => mappings.Resolve(hub));
        mappings.Locate(hub.Id, file);
        File.WriteAllText(file, "New original bytes");
        Assert.Equal("New original bytes", File.ReadAllText(mappings.Resolve(hub)));
        Assert.Equal("First document bytes", Read(owned));
        Assert.Null(new FileMappings(Path.Combine(_temporary, "Device"), Path.Combine(_temporary, "Other")).LocatedFile(hub.Id));

        // Replacing the connection gives it a new identity; a stale form is refused.
        var replacement = Source("Replacement.txt", "Replacement document");
        var newer = FileHubs.Prepare(Root, new FileHubRequest
        {
            NotePath = plan.NotePath, ExpectedContent = plan.Content, Original = hub,
            Reference = mappings.Reference(replacement, "conn-2", []), SourcePath = replacement, Storage = FileStorage.External,
        });
        FileHubs.Apply(Root, newer);
        Assert.Equal("conn-2", FileHub.From(Read(plan.NotePath))!.Id);
        Assert.Equal([owned], FileAttachment.All(Read(plan.NotePath)).Select(attachment => attachment.Path));
        Assert.Throws<NoteOperationException>(() => FileHubs.Prepare(Root, new FileHubRequest
        {
            NotePath = plan.NotePath, ExpectedContent = plan.Content, Original = hub, Reference = hub, Storage = FileStorage.External,
        }));
    }

    [Fact]
    public void StaleNotesAndChangedOriginalsWriteNothing()
    {
        var file = Source();
        Write("Note.md", "---\nzerus-id: note\nforeign:\n  keep: [one, two]\n---\n# Note\nOriginal prose.\n");
        var content = Read("Note.md");
        var plan = FileHubs.Prepare(Root, new FileHubRequest
        {
            NotePath = "Note.md", ExpectedContent = content, Reference = new FileHub("new", "Original report.txt", FileHubKind.Local), SourcePath = file, Storage = FileStorage.Copy,
        }, NextId);
        Write("Note.md", content + "Outside edit\n");
        Assert.Throws<NoteOperationException>(() => FileHubs.Apply(Root, plan));
        Assert.False(Directory.Exists(Full(".zerus/attachments")));
        Assert.Equal(content + "Outside edit\n", Read("Note.md"));

        var fresh = Read("Note.md");
        var again = FileHubs.Prepare(Root, new FileHubRequest
        {
            NotePath = "Note.md", ExpectedContent = fresh, Reference = new FileHub("new", "Original report.txt", FileHubKind.Local), SourcePath = file, Storage = FileStorage.Copy,
        }, NextId);
        File.WriteAllText(file, "Changed while saving");
        Assert.Throws<NoteOperationException>(() => FileHubs.Apply(Root, again));
        Assert.Equal(fresh, Read("Note.md"));

        foreach (var path in new[] { "../outside.pdf", "/absolute.pdf", "C:\\outside.pdf", "a//b.pdf", "a/./b.pdf" })
        {
            Assert.Null(FileHub.From($"---\nzerus-file-id: file\nzerus-file-name: File.pdf\nzerus-file-kind: vault\nzerus-file-path: {path}\n---\n# Preserved\n"));
        }
        Assert.Equal(new FileHub("file", "File.pdf", FileHubKind.Vault, "a/b.pdf"), FileHub.From("---\nzerus-file-id: file\nzerus-file-name: File.pdf\nzerus-file-kind: vault\nzerus-file-path: ./a\\b.pdf\n---\n"));
    }

    [Fact]
    public void SharedLocationsPreserveForeignRecordsAndProtectUsedLocations()
    {
        Write(FileLocations.RelativePath, """{"version":1,"foreign":{"keep":true},"locations":[{"id":"base","name":"Documents","foreign":17},"future record"]}""");
        var locations = FileLocations.Read(Root);
        Assert.NotNull(locations.Warning);
        locations = FileLocations.Change(Root, new FileLocationChange.Rename(locations.Locations[0], "Library"));
        Assert.Equal("{\n  \"foreign\" : {\n    \"keep\" : true\n  },\n  \"locations\" : [\n    {\n      \"foreign\" : 17,\n      \"id\" : \"base\",\n      \"name\" : \"Library\"\n    },\n    \"future record\"\n  ],\n  \"version\" : 1\n}", Read(FileLocations.RelativePath));
        locations = FileLocations.Change(Root, new FileLocationChange.Add("nested", "  Projects "));
        Assert.Equal([new FileLocation("base", "Library"), new FileLocation("nested", "Projects")], locations.Locations);
        Assert.Throws<NoteOperationException>(() => FileLocations.Change(Root, new FileLocationChange.Add("nested", "Again")));
        Assert.Throws<NoteOperationException>(() => FileLocations.Change(Root, new FileLocationChange.Rename(new FileLocation("base", "Documents"), "Stale")));
        Assert.Throws<NoteOperationException>(() => FileLocations.Change(Root, new FileLocationChange.Add("x", "Two\nlines")));

        var mappings = new FileMappings(Path.Combine(_temporary, "Device"), Root);
        var baseFolder = Path.Combine(_temporary, "Sources");
        var nested = Path.Combine(baseFolder, "Projects");
        Directory.CreateDirectory(nested);
        var file = Path.Combine(nested, "Brief.txt");
        File.WriteAllText(file, "Portable document");
        mappings.MapLocation("base", baseFolder);
        mappings.MapLocation("nested", nested);
        var reference = mappings.Reference(file, "file", locations.Locations);
        Assert.Equal(new FileHub("file", "Brief.txt", FileHubKind.Location, "Brief.txt", "nested"), reference);
        Assert.Equal(file, mappings.Resolve(reference));
        Assert.Equal(new FileHub("file", "Brief.txt", FileHubKind.Location, "Projects/Brief.txt", "base"), mappings.Reference(file, "file", [locations.Locations[0]]));
        Assert.Throws<NoteOperationException>(() => mappings.Resolve(new FileHub("x", "x", FileHubKind.Location, "../Outside.txt", "nested")));

        Write(".trash/Linked.md", reference.Setting("---\nzerus-id: linked\nforeign:\n  preserve: true\n---\n# Linked document\n"));
        var bytes = Read(FileLocations.RelativePath);
        Assert.Throws<NoteOperationException>(() => FileLocations.Change(Root, new FileLocationChange.Remove(locations.Locations[1])));
        Assert.Equal(bytes, Read(FileLocations.RelativePath));
        File.Delete(Full(".trash/Linked.md"));
        FileLocations.Change(Root, new FileLocationChange.Remove(locations.Locations[1]));
        Assert.DoesNotContain("nested", Read(FileLocations.RelativePath), StringComparison.Ordinal);

        Write(FileLocations.RelativePath, """{"version":99,"locations":["future"]}""");
        Assert.Throws<NoteOperationException>(() => FileLocations.Change(Root, new FileLocationChange.Add("no", "No")));
        Assert.Equal("""{"version":99,"locations":["future"]}""", Read(FileLocations.RelativePath));
    }

    [Fact]
    public void LocatedLocalFilesArePromotedOnceTheirFolderIsMapped()
    {
        var folder = Path.Combine(_temporary, "Shared");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "Plan.pdf");
        File.WriteAllText(file, "pdf");
        FileLocations.Change(Root, new FileLocationChange.Add("loc", "Shared"));
        var mappings = new FileMappings(Path.Combine(_temporary, "Device"), Root);
        var local = new FileHub("hub", "Plan.pdf", FileHubKind.Local);
        Write("Plan.md", local.Setting("---\nzerus-id: plan\n---\n# Plan\n"));
        mappings.Locate("hub", file);
        Assert.Empty(FileHubs.PromoteLocal(Root, mappings));
        mappings.MapLocation("loc", folder);
        Assert.Equal(["Plan.md"], FileHubs.PromoteLocal(Root, mappings));
        Assert.Equal(new FileHub("hub", "Plan.pdf", FileHubKind.Location, "Plan.pdf", "loc"), FileHub.From(Read("Plan.md")));
        Assert.Null(mappings.LocatedFile("hub"));
        Assert.Equal(file, mappings.Resolve(FileHub.From(Read("Plan.md"))!));
    }

    // ---- External notes ----

    private (ExternalNotes Notes, ExternalMoveStore Moves, string Project, string Source, byte[] Bytes) External(string text, bool bom = false)
    {
        var project = Path.Combine(_temporary, "Project");
        Directory.CreateDirectory(Path.Combine(project, "figures"));
        var source = Path.Combine(project, "Original source.markdown");
        byte[] bytes = bom ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(source, bytes);
        var device = Path.Combine(_temporary, "Private");
        return (new ExternalNotes(Path.Combine(device, "ExternalNotes")), new ExternalMoveStore(Path.Combine(device, "ExternalNotes", "Moves")), project, source, bytes);
    }

    [Fact]
    public void ExternalFilesAreEditedInPlaceWithDraftsAndConflictChecks()
    {
        var (notes, _, project, source, bytes) = External("---\r\nforeign: x\r\n---\r\n# Source\r\n\r\nOriginal writing.\r\n", bom: true);
        Assert.Throws<NoteOperationException>(() => notes.Open(Path.Combine(project, "figures")));
        File.WriteAllText(Path.Combine(project, "notes.txt"), "x");
        Assert.Throws<NoteOperationException>(() => notes.Open(Path.Combine(project, "notes.txt")));
        var snapshot = notes.Open(source);
        Assert.True(snapshot.HasBom);
        Assert.Equal("---\r\nforeign: x\r\n---\r\n# Source\r\n\r\nOriginal writing.\r\n", snapshot.Content);
        Assert.Equal("Original source.markdown", snapshot.Entry.Name);
        Assert.Equal("Project", snapshot.Entry.Parent);
        Assert.Equal(snapshot.Entry.Id, notes.Open(source).Entry.Id);
        Assert.Single(notes.Entries());

        var saved = notes.Save(snapshot, snapshot.Content.Replace("Original", "Edited", StringComparison.Ordinal));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("---\r\nforeign: x\r\n---\r\n# Source\r\n\r\nEdited writing.\r\n")], File.ReadAllBytes(source));
        Assert.Throws<NoteOperationException>(() => notes.Save(snapshot, "stale"));
        File.WriteAllText(source, "# Outside edit\n");
        Assert.Throws<NoteOperationException>(() => notes.Save(saved, "mine"));
        Assert.Equal("# Outside edit\n", File.ReadAllText(source));
        Assert.Equal("# Outside edit\n", notes.Refresh(saved).Content);

        var draft = ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, saved.Bytes, "Unsaved words");
        notes.KeepDraft(draft, null);
        Assert.True(notes.Draft(snapshot.Entry.Id)!.Same(draft));
        Assert.Throws<NoteOperationException>(() => notes.KeepDraft(draft with { Content = "Other window" }, null));
        Assert.Throws<NoteOperationException>(() => notes.Forget(snapshot.Entry.Id));
        var clean = ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, File.ReadAllBytes(source), "# Outside edit\n");
        notes.KeepDraft(clean, draft);
        notes.Forget(snapshot.Entry.Id);
        Assert.Empty(notes.Entries());
        Assert.Null(notes.Draft(snapshot.Entry.Id));
        Assert.Equal("# Outside edit\n", File.ReadAllText(source));
        _ = bytes;
    }

    [Fact]
    public void ProjectImportsAssetsIntoItsFolderRelativeToTheMarkdownFile()
    {
        var (notes, _, project, source, bytes) = External("# Source\n");
        var snapshot = notes.Open(source);
        var access = notes.MapProject(snapshot, project);
        var reference = access.ImportAsset("Spaced image.png", [1, 2, 3]);
        Assert.StartsWith("./assets/", reference, StringComparison.Ordinal);
        Assert.EndsWith("-Spaced%20image.png", reference, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3], access.Read(reference));
        Assert.Single(Directory.GetFiles(Path.Combine(project, "assets")));
        Assert.Equal(bytes, File.ReadAllBytes(source));

        // A file in a subfolder refers back up to the project's assets.
        var nested = Path.Combine(project, "Nested", "Second.md");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, "# Second\n");
        var second = notes.MapProject(notes.Open(nested), project);
        var up = second.ImportAsset("a/b:c.png", [4]);
        Assert.StartsWith("../assets/", up, StringComparison.Ordinal);
        Assert.EndsWith("-a-b-c.png", up, StringComparison.Ordinal);
        Assert.Equal([4], second.Read(up));

        // A removed project folder is refused, never recreated.
        Directory.Delete(project, recursive: true);
        Assert.Throws<NoteOperationException>(() => access.ImportAsset("Image.png", [5]));
        Assert.False(Directory.Exists(project));
    }

    private const string TransferText = "---\r\nforeign: 'Keep: exact'\r\nzerus-id: external-source\r\n---\r\n# Source\r\n\r\n![Chart](figures/one%20chart.png#small)\r\n\r\n<img src=\"./figures/one%20chart.png\" alt=\"Keep &amp; exact\">\r\n\r\n[Report](report.pdf#page=2)\r\n\r\n[Other](Other.md)\r\n\r\n`![Literal](not-selected.png)`\r\n\r\n```md\r\n![Code](not-selected.png)\r\n```\r\n";

    [Fact]
    public void CopyCommitsPortableMarkdownAndDeduplicatedResourcesWithoutChangingTheOriginal()
    {
        var (notes, moves, project, source, bytes) = External(TransferText, bom: true);
        File.WriteAllBytes(Path.Combine(project, "figures", "one chart.png"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(project, "report.pdf"), "%PDF-transfer-snapshot");
        var snapshot = notes.Open(source);
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.Prepare(Root, snapshot, null, "Projects", ExternalTransferMode.Copy));
        var access = notes.MapProject(snapshot, project);
        Assert.Equal(access.Root, notes.Project(snapshot)!.Root);
        var review = ExternalTransfer.Prepare(Root, snapshot, access, "Projects", ExternalTransferMode.Copy, NextId);
        Assert.Equal(2, review.Assets.Count);
        Assert.False(Directory.Exists(Full("Projects")));
        Assert.Equal("Projects/Original source.md", review.Path);
        Assert.Equal(
            "---\r\nforeign: 'Keep: exact'\r\nzerus-id: \"" + Id(1) + "\"\r\n---\r\n# Source\r\n\r\n![Chart](assets/" + Id(2) + "-one%20chart.png#small)\r\n\r\n"
            + "<img src=\"assets/" + Id(2) + "-one%20chart.png\" alt=\"Keep &amp; exact\">\r\n\r\n[Report](assets/" + Id(3) + "-report.pdf#page=2)\r\n\r\n[Other](Other.md)\r\n\r\n"
            + "`![Literal](not-selected.png)`\r\n\r\n```md\r\n![Code](not-selected.png)\r\n```\r\n", review.Content);
        Assert.Contains("Links to other Markdown notes keep their source paths. Check those connections in the destination vault before moving the original.", review.Warnings);
        Assert.Contains("The vault copy uses UTF-8 without a byte-order marker.", review.Warnings);

        var outcome = ExternalTransfer.Commit(Root, review, notes, moves);
        Assert.False(outcome.SourceRemoved);
        Assert.False(outcome.RecoveryPending);
        Assert.Null(outcome.Message);
        Assert.Equal(Encoding.UTF8.GetBytes(review.Content), File.ReadAllBytes(Full(review.Path)));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Full("assets/" + Id(2) + "-one chart.png")));
        Assert.Equal("%PDF-transfer-snapshot", Read("assets/" + Id(3) + "-report.pdf"));
        Assert.Equal(2, Directory.GetFiles(Full("assets")).Length);
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.False(Directory.Exists(Path.Combine(project, ".zerus")));
        Assert.Single(notes.Entries());
        Assert.Empty(moves.Pending());
    }

    [Fact]
    public void MoveRemovesOnlyTheReviewedMarkdownAndKeepsItsIdentity()
    {
        var (notes, moves, project, source, _) = External("---\nforeign: 'Keep: exact'\nzerus-id: external-source\n---\n# Source\n\n![Chart](figures/chart.png)\n", bom: true);
        File.WriteAllBytes(Path.Combine(project, "figures", "chart.png"), [9, 9]);
        var other = Path.Combine(project, "Other.md");
        File.WriteAllText(other, "# Another original\n");
        var otherEntry = notes.Open(other).Entry;
        var snapshot = notes.Open(source);
        var review = ExternalTransfer.Prepare(Root, snapshot, notes.MapProject(snapshot, project), "", ExternalTransferMode.Move, NextId);
        Assert.Equal("---\nforeign: 'Keep: exact'\nzerus-id: external-source\n---\n# Source\n\n![Chart](assets/" + Id(1) + "-chart.png)\n", review.Content);
        var outcome = ExternalTransfer.Commit(Root, review, notes, moves);
        Assert.True(outcome.SourceRemoved);
        Assert.False(outcome.RecoveryPending);
        Assert.False(File.Exists(source));
        Assert.Equal(review.Content, Read("Original source.md"));
        Assert.Equal([9, 9], File.ReadAllBytes(Path.Combine(project, "figures", "chart.png")));
        Assert.Equal("# Another original\n", File.ReadAllText(other));
        Assert.Equal([otherEntry.Id], notes.Entries().Select(entry => entry.Id));
        Assert.Empty(moves.Pending());
    }

    [Fact]
    public void StaleSourcesDestinationsAndAttachmentsRejectTransfersBeforeAnyWrite()
    {
        foreach (var change in new[] { "source", "destination", "asset" })
        {
            var (notes, moves, project, source, bytes) = External("# Source\n\n![Chart](figures/chart.png)\n");
            File.WriteAllBytes(Path.Combine(project, "figures", "chart.png"), [1]);
            var snapshot = notes.Open(source);
            var review = ExternalTransfer.Prepare(Root, snapshot, notes.MapProject(snapshot, project), "Projects", ExternalTransferMode.Move, NextId);
            var expected = bytes;
            switch (change)
            {
                case "source":
                    expected = Encoding.UTF8.GetBytes("# Newer outside writing\n");
                    File.WriteAllBytes(source, expected);
                    break;
                case "destination":
                    Write(review.Path, "# A different note\n");
                    break;
                default:
                    File.WriteAllBytes(Path.Combine(project, "figures", "chart.png"), [2]);
                    break;
            }
            Assert.ThrowsAny<Exception>(() => ExternalTransfer.Commit(Root, review, notes, moves));
            Assert.Equal(expected, File.ReadAllBytes(source));
            if (change == "destination") Assert.Equal("# A different note\n", Read(review.Path));
            else Assert.False(File.Exists(Full(review.Path)));
            Assert.False(Directory.Exists(Full("assets")));
            foreach (var record in moves.Pending()) moves.Finish(record);
            Directory.Delete(Root, recursive: true);
            Directory.CreateDirectory(Root);
            Directory.Delete(Path.Combine(_temporary, "Private"), recursive: true);
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public void DeniedRemovalKeepsTheCopyAndJournalAndAReviewedRetryCompletesTheSameMove()
    {
        var (notes, moves, _, source, bytes) = External("---\nzerus-id: external-source\n---\n# Source\n\nOriginal writing.\n", bom: true);
        var snapshot = notes.Open(source);
        var review = ExternalTransfer.Prepare(Root, snapshot, null, "", ExternalTransferMode.Move, NextId);
        File.SetAttributes(source, FileAttributes.ReadOnly);
        var partial = ExternalTransfer.Commit(Root, review, notes, moves);
        Assert.False(partial.SourceRemoved);
        Assert.True(partial.RecoveryPending);
        Assert.NotNull(partial.Message);
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(review.Content, Read(partial.Path));
        var record = Assert.Single(moves.Pending());
        Assert.Equal(ExternalMovePhase.Copied, record.Phase);
        Assert.Equal(bytes, record.SourceBytes);
        File.SetAttributes(source, FileAttributes.Normal);

        var reopened = notes.Reopen(Assert.Single(notes.Entries()).Id);
        var copy = File.ReadAllBytes(Full(partial.Path));
        Write(partial.Path, "# A newer vault edit\n");
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.PreparePendingMove(Root, record, reopened));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        WriteIn(Root, partial.Path, copy);
        var resumed = ExternalTransfer.PreparePendingMove(Root, record, reopened);
        var result = ExternalTransfer.Commit(Root, resumed, notes, moves);
        Assert.True(result.SourceRemoved);
        Assert.False(result.RecoveryPending);
        Assert.Equal(partial.Path, result.Path);
        Assert.False(File.Exists(source));
        Assert.Empty(moves.Pending());
        Assert.Empty(notes.Entries());
    }

    [Fact]
    public void PendingMoveRecoveryExportsTheRetainedOriginalAndDiscardsOnlyItsRecord()
    {
        var (notes, moves, project, source, bytes) = External("# Source\n\nOriginal writing.\n", bom: true);
        var snapshot = notes.Open(source);
        var review = ExternalTransfer.Prepare(Root, snapshot, null, "", ExternalTransferMode.Move, NextId);
        File.SetAttributes(source, FileAttributes.ReadOnly);
        Assert.True(ExternalTransfer.Commit(Root, review, notes, moves).RecoveryPending);
        File.SetAttributes(source, FileAttributes.Normal);
        var record = Assert.Single(moves.Pending());
        Assert.Equal("\uFEFF# Source\n\nOriginal writing.\n", ExternalMoveRecovery.RetainedMarkdown(record));
        Assert.Equal("Recovered Original source.markdown", ExternalMoveRecovery.SuggestedName(record));

        // The original, the vault copy and the private folders are refused.
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.ExportOriginal(record, source, notes, moves));
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.ExportOriginal(record, Full(review.Path), notes, moves));
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.ExportOriginal(record, Path.Combine(moves.Directory, "copy.md"), notes, moves));
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.ExportOriginal(record, Path.Combine(notes.Directory, "copy.md"), notes, moves));
        File.WriteAllText(source, "# Edited original\n");
        var target = Path.Combine(_temporary, "Recovered.md");
        ExternalMoveRecovery.ExportOriginal(record, target, notes, moves);
        Assert.Equal(bytes, File.ReadAllBytes(target));
        Assert.Equal(review.Content, Read(review.Path));

        ExternalMoveRecovery.Discard(record, moves);
        Assert.Empty(moves.Pending());
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.ExportOriginal(record, target, notes, moves));
        Assert.Throws<NoteOperationException>(() => ExternalMoveRecovery.Discard(record, moves));
        Assert.Equal("# Edited original\n", File.ReadAllText(source));
        Assert.Single(notes.Entries());
        Assert.True(Directory.Exists(project));
    }

    [Fact]
    public void FinishingAPendingMoveNeverRemovesARecreatedOriginal()
    {
        var (notes, moves, _, source, _) = External("# Source\n\nOriginal writing.\n");
        var snapshot = notes.Open(source);
        var review = ExternalTransfer.Prepare(Root, snapshot, null, "", ExternalTransferMode.Move, NextId);
        File.SetAttributes(source, FileAttributes.ReadOnly);
        Assert.True(ExternalTransfer.Commit(Root, review, notes, moves).RecoveryPending);
        File.SetAttributes(source, FileAttributes.Normal);
        var record = Assert.Single(moves.Pending());
        ExternalTransfer.RemoveOriginal(snapshot, record);
        Assert.False(File.Exists(source));
        File.WriteAllText(source, "# A newly recreated original\n");
        var restarted = new ExternalMoveStore(moves.Directory);
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.FinishPendingMove(Path.Combine(_temporary, "Elsewhere"), record, notes, restarted));
        ExternalTransfer.FinishPendingMove(Root, Assert.Single(restarted.Pending()), notes, restarted);
        Assert.Equal("# A newly recreated original\n", File.ReadAllText(source));
        Assert.Equal(review.Content, Read(review.Path));
        Assert.Empty(notes.Entries());
        Assert.Empty(restarted.Pending());
        Assert.Equal(review.Source.Entry.Id.ToString("D"), new AppleNote(review.Path, review.Content).StableId);
    }

    [Fact]
    public void ImportNamesAndRefusalsFollowTheAppleRules()
    {
        Assert.Equal("a-b-c", ExternalTransfer.SafeName("a/b:c"));
        Assert.Equal("Untitled", ExternalTransfer.SafeName(".."));
        Assert.Equal(160, Encoding.UTF8.GetByteCount(ExternalTransfer.SafeName(new string('é', 100))));
        Assert.Equal("chart.png", ExternalTransfer.AssetName("chart.png"));
        Assert.Equal("x." + new string('a', 20), ExternalTransfer.AssetName("x." + new string('a', 30)));
        var (notes, _, _, source, _) = External("---\nzerus-file-id: f\nzerus-file-name: F\nzerus-file-kind: local\n---\n# Card\n");
        var snapshot = notes.Open(source);
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.Prepare(Root, snapshot, null, "", ExternalTransferMode.Copy));
        File.WriteAllText(source, "# Plain\n");
        snapshot = notes.Refresh(snapshot);
        foreach (var folder in new[] { ".zerus", "assets", "a/../b", "Work/.hidden" })
        {
            Assert.Throws<NoteOperationException>(() => ExternalTransfer.Prepare(Root, snapshot, null, folder, ExternalTransferMode.Copy));
        }
        Write("Inside.md", "# Inside\n");
        var inside = notes.Open(Full("Inside.md"));
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.Prepare(Root, inside, null, "", ExternalTransferMode.Copy));
        Write("Original source.md", "# Taken\n");
        Assert.Equal("Original source 2.md", ExternalTransfer.Prepare(Root, snapshot, null, "", ExternalTransferMode.Copy).Path);
    }

    // ---- Round trips against a copy of the real vault metadata ----

    [Fact]
    public void RealVaultSavedLinksAndLocationsRoundTripInACopy()
    {
        var real = Environment.GetEnvironmentVariable("ZERUS_ROUNDTRIP_VAULT") ?? @"F:\iCloudDrive\Zerus";
        if (!File.Exists(Path.Combine(real, ".zerus", "links.json")))
        {
            return;
        }
        var copy = Path.Combine(_temporary, "RealCopy");
        Directory.CreateDirectory(Path.Combine(copy, ".zerus", "links"));
        File.Copy(Path.Combine(real, ".zerus", "links.json"), Path.Combine(copy, ".zerus", "links.json"));
        foreach (var file in Directory.GetFiles(Path.Combine(real, ".zerus", "links"), "*.md"))
        {
            File.Copy(file, Path.Combine(copy, ".zerus", "links", Path.GetFileName(file)));
        }
        if (File.Exists(Path.Combine(real, ".zerus", "file-locations.json")))
        {
            File.Copy(Path.Combine(real, ".zerus", "file-locations.json"), Path.Combine(copy, ".zerus", "file-locations.json"));
        }
        var indexBytes = File.ReadAllBytes(Path.Combine(copy, ".zerus", "links.json"));
        var index = SavedLinks.ReadIndex(copy);
        var links = SavedLinks.All(copy);
        Assert.Equal(index.Order(StringComparer.Ordinal), links.Where(link => link.Unfiled).Select(link => link.Path).Order(StringComparer.Ordinal));
        foreach (var link in links)
        {
            var canonical = WebAddress.Canonical(link.Link.Address);
            Assert.NotNull(canonical);
            var body = new AppleNote(link.Path, link.Content).Body;
            var without = SavedLinks.WithoutUrl(body, link.Link.Address);
            Assert.NotEqual(body, without);
            // Swift semantics: removing the card and adding it back is stable, and
            // equals the original whenever the card was written by withURL.
            var card = SavedLinks.WithUrl(without, link.Link.Address);
            Assert.Equal(without, SavedLinks.WithoutUrl(card, link.Link.Address));
            Assert.True(card == body || card == body + "\n", link.Path);

            // An equivalent address is a no-op; a real change and back restores the body.
            Assert.Equal(link.Content, SavedLinks.UpdateAddress(copy, link.Path, link.Content, canonical!));
            var changed = SavedLinks.UpdateAddress(copy, link.Path, link.Content, canonical + (canonical!.Contains('?', StringComparison.Ordinal) ? "&zerus-roundtrip=1" : "?zerus-roundtrip=1"));
            var restored = SavedLinks.UpdateAddress(copy, link.Path, changed, canonical);
            Assert.Equal(card, new AppleNote(link.Path, restored).Body);
            Assert.Equal(canonical, SavedLink.From(restored)!.Address);
        }
        Assert.Equal(indexBytes, File.ReadAllBytes(Path.Combine(copy, ".zerus", "links.json")));
        Assert.Equal(links[0].Path, SavedLinks.Create(copy, links[0].Link.Address, "Duplicate", NextId).Path);

        if (File.Exists(Path.Combine(copy, ".zerus", "file-locations.json")))
        {
            var locations = FileLocations.Read(copy);
            Assert.Null(locations.Warning);
            var first = locations.Locations[0];
            FileLocations.Change(copy, new FileLocationChange.Rename(first, first.Name + " (renamed)"));
            var after = FileLocations.Change(copy, new FileLocationChange.Rename(FileLocations.Read(copy).Locations[0], first.Name));
            Assert.Equal(locations.Locations, after.Locations);
            var expected = new StringBuilder("{\n  \"locations\" : [\n");
            expected.AppendJoin(",\n", locations.Locations.Select(location => $"    {{\n      \"id\" : \"{location.Id}\",\n      \"name\" : \"{location.Name}\"\n    }}"));
            expected.Append("\n  ],\n  \"version\" : 1\n}");
            Assert.Equal(expected.ToString(), File.ReadAllText(Path.Combine(copy, ".zerus", "file-locations.json")));
            Assert.Equal(locations.Locations.Count.ToString(CultureInfo.InvariantCulture), FileLocations.Read(copy).Locations.Count.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>URL(string:) on iOS 17/macOS 14 encodes invalid characters
    /// and relativePath decodes them, so they read as written.</summary>
    [Theory]
    [InlineData("my image.png", "my image.png")]
    [InlineData("caf%C3%A9 é.png", "café é.png")]
    [InlineData("a%20b.png?x=1#top", "a b.png")]
    [InlineData("images/a{b}|c.png", "images/a{b}|c.png")]
    [InlineData("file:///C:/Images/a%20b.png", "C:/Images/a b.png")]
    [InlineData("https://example.com/a.png", null)]
    public void LocalPathsDecodeLikeAppleUrls(string value, string? expected)
    {
        Assert.Equal(expected, ExternalTransfer.LocalPath(value));
    }

    [Theory]
    [InlineData("50%.png")]
    [InlineData("1:2/c.png")]
    public void LocalPathsWithUncertainAddressesAreRefused(string value)
    {
        Assert.Throws<NoteOperationException>(() => ExternalTransfer.LocalPath(value));
    }
}
