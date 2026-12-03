#pragma warning disable CA1861 // Fixture name lists read like the Swift tests.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>Version history parity with native-ios/Sources/NativeHistory*.swift.
/// Scenarios port native-ios/Tests/NativeHistoryTests.swift,
/// NativeHistoryMaintenanceTests.swift and
/// native-macos/Tests/MacHistoryDifferenceTests.swift.</summary>
public sealed class HistoryTests : IDisposable
{
    private const string Origin = "origin-fixture";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-history-{Guid.CreateVersion7()}");
    private readonly ITestOutputHelper _output;

    public HistoryTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text) => WriteBytes(relative, NoteEdit.Utf8.GetBytes(text));

    private void WriteBytes(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private string Read(string relative) => VaultFiles.ReadText(Full(relative));

    private static string Hash(string text) => Hash(Encoding.UTF8.GetBytes(text));

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Quote(string text) => AppleFrontmatter.JsonQuote(text).Replace("\\/", "/", StringComparison.Ordinal);

    /// <summary>A save as the app performs it: history, then the note.</summary>
    private HistorySaveResult Save(string path, string next)
    {
        var current = Read(path);
        var (_, history) = NoteHistory.SaveNote(_root, path, next, Metadata.ContentRevision(current), originId: Origin);
        Assert.Equal(next, Read(path));
        return history;
    }

    private Dictionary<string, byte[]> Records(string noteId)
    {
        var folder = Full(".zerus/history/notes/" + noteId);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.json").ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes, StringComparer.Ordinal)
            : [];
    }

    private static Dictionary<string, object?> Json(byte[] bytes) => (Dictionary<string, object?>)AppleJson.Parse(bytes)!;

    private static AppleJsonNumber N(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    private void Settings(bool enabled, int? limit) => HistoryMaintenance.Apply(_root, HistoryMaintenance.PrepareSettings(_root, enabled, limit));

    // ---- Exact record bytes ----

    [Fact]
    public void ASaveWritesTheAppleBaselineCheckpointAndDeltaBytes()
    {
        const string before = "---\nzerus-id: history-note\n---\n# Note\nFirst\n";
        const string after = before + "Second \"quoted\" /path\tend\n";
        Write("Note.md", before);
        var result = Save("Note.md", after);
        Assert.Equal(new HistorySaveResult(2, 0, 0, null), result);
        var records = Records("history-note").Values.Select(bytes => (Bytes: bytes, Value: Json(bytes))).ToList();
        var baseline = records.Single(record => record.Value["parentId"] is null);
        var delta = records.Single(record => record.Value["parentId"] is not null);
        var (id0, t0) = ((string)baseline.Value["id"]!, (string)baseline.Value["timestamp"]!);
        var (id1, t1) = ((string)delta.Value["id"]!, (string)delta.Value["timestamp"]!);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}$", id0);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", t0);
        Assert.True(string.CompareOrdinal(t1, t0) > 0);
        Assert.Equal(
            "{\"baseHash\":null,\"content\":" + Quote(before) + ",\"depth\":0,\"id\":\"" + id0 + "\",\"images\":[],\"kept\":false,\"kind\":\"checkpoint\","
            + "\"label\":\"History started\",\"noteId\":\"history-note\",\"originId\":\"origin-fixture\",\"parentId\":null,\"resultHash\":\"" + Hash(before)
            + "\",\"schema\":1,\"source\":\"desktop\",\"timestamp\":\"" + t0 + "\"}",
            Encoding.UTF8.GetString(baseline.Bytes));
        Assert.Equal(
            "{\"baseHash\":\"" + Hash(before) + "\",\"delta\":{\"inserted\":\"Second \\\"quoted\\\" /path\\tend\\n\",\"removed\":\"\",\"start\":" + before.Length
            + "},\"depth\":1,\"id\":\"" + id1 + "\",\"images\":[],\"kept\":false,\"kind\":\"delta\",\"label\":null,\"noteId\":\"history-note\",\"originId\":\"origin-fixture\",\"parentId\":\""
            + id0 + "\",\"resultHash\":\"" + Hash(after) + "\",\"schema\":1,\"source\":\"desktop\",\"timestamp\":\"" + t1 + "\"}",
            Encoding.UTF8.GetString(delta.Bytes));
        Assert.False(File.Exists(Full(".zerus/history-settings.json")), "Saving never creates history settings");

        // The third save from the delta is depth 2 (delta); the fourth is a checkpoint.
        Save("Note.md", after + "Third\n");
        Save("Note.md", after + "Third\nFourth\n");
        var listing = NoteHistory.List(_root, "Note.md");
        Assert.Equal([3, 2, 1, 0], listing.Versions.Select(version => version.Depth));
        Assert.Equal([true, false, false, true], listing.Versions.Select(version => version.Checkpoint));
        Assert.Equal(after + "Third\nFourth\n", NoteHistory.Read(listing.Versions[0]));
        Assert.Equal(before, NoteHistory.Read(listing.Versions[^1]));
        Assert.Equal("History started", listing.Versions[^1].Title);
        Assert.Equal("desktop", listing.Versions[0].Detail);
    }

    [Fact]
    public void FrozenImagesAreHashedIntoBlobsWithTheirExtension()
    {
        var image = new byte[] { 137, 80, 78, 71, 1, 2, 3 };
        WriteBytes("assets/Plot.PNG", image);
        const string before = "---\nzerus-id: image-note\n---\n# Note\n";
        const string after = before + "![Plot](assets/Plot.PNG) ![Gone](missing/x.jpeg) ![Web](https://example.com/a.png)\n";
        Write("Note.md", before);
        Save("Note.md", after);
        var record = Records("image-note").Values.Select(Encoding.UTF8.GetString).Single(text => text.Contains("\"kind\":\"delta\"", StringComparison.Ordinal));
        Assert.Contains("\"images\":[{\"extension\":\"png\",\"hash\":\"" + Hash(image) + "\",\"path\":\"assets/Plot.PNG\"},{\"extension\":\"jpeg\",\"hash\":null,\"path\":\"missing/x.jpeg\"}]", record, StringComparison.Ordinal);
        Assert.Equal(image, File.ReadAllBytes(Full(".zerus/history/blobs/" + Hash(image))));
        var latest = NoteHistory.List(_root, "Note.md").Versions[0];
        Assert.True(latest.Incomplete, "An uncaptured image makes the version incomplete, as on the Mac");
        Assert.Contains("](.zerus/history/blobs/" + Hash(image) + ")", NoteHistory.Preview(latest), StringComparison.Ordinal);
        Assert.Contains("](zerus-history-unavailable:missing/x.jpeg)", NoteHistory.Preview(latest), StringComparison.Ordinal);
    }

    [Fact]
    public void SavedImagesPageEightAtATimeAndRevisionFilesListTheirConnectionAndAttachments()
    {
        const string before = "---\nzerus-id: paged-note\n---\n# Note\n";
        var body = new StringBuilder(before);
        var hashes = new List<string>();
        for (var index = 0; index < 10; index++)
        {
            var image = new byte[] { 137, 80, 78, 71, (byte)index };
            WriteBytes($"assets/{index}.png", image);
            hashes.Add(Hash(image));
            body.Append(CultureInfo.InvariantCulture, $"![I{index}](assets/{index}.png)\n");
        }
        // A repeated image counts once.
        body.Append("![Again](assets/0.png)\n");
        Write("Note.md", before);
        Save("Note.md", body.ToString());
        var latest = NoteHistory.List(_root, "Note.md").Versions[0];
        var images = HistorySavedFiles.Images(latest);
        Assert.Equal(hashes.Select(hash => ".zerus/history/blobs/" + hash), images);
        Assert.Equal(2, HistorySavedFiles.Pages(images.Count));
        Assert.Equal(8, HistorySavedFiles.Page(images, 0).Count);
        Assert.Equal(images.Skip(8), HistorySavedFiles.Page(images, 1));
        Assert.Equal(images.Skip(8), HistorySavedFiles.Page(images, 5));
        Assert.Equal(1, HistorySavedFiles.Pages(0));

        const string revision = "---\nzerus-file-id: hub\nzerus-file-name: Report.pdf\nzerus-file-kind: vault\nzerus-file-path: .zerus/revisions/notes/n/files/r-1/0-Report.pdf\nzerus-attachments:\n  - '{\"id\":\"a\",\"kind\":\"vault\",\"name\":\"Plot.png\",\"path\":\".zerus/revisions/notes/n/files/r-1/1-Plot.png\"}'\n  - '{\"id\":\"hub\",\"kind\":\"vault\",\"name\":\"Dup\",\"path\":\"x.pdf\"}'\n---\n# Note\n";
        var files = HistorySavedFiles.Files(revision);
        Assert.Equal(["Report.pdf", "Plot.png"], files.Select(file => file.Name));
        WriteBytes(".zerus/revisions/notes/n/files/r-1/1-Plot.png", [1, 2]);
        Assert.Equal([1, 2], HistorySavedFiles.Read(_root, files[1]));
        Assert.Throws<HistoryException>(() => HistorySavedFiles.Read(_root, files[0]));
        Assert.Throws<HistoryException>(() => HistorySavedFiles.Read(_root, new HistorySavedFile("x", "x", "../outside.txt")));
        Assert.Throws<HistoryException>(() => HistorySavedFiles.Read(_root, new HistorySavedFile("x", "x", null)));
    }

    [Fact]
    public void ADeltaNeverSplitsASurrogatePair()
    {
        Assert.Equal((0, "😀", "😁"), HistoryText.Delta("😀", "😁"));
        Assert.Equal((2, "😀", "😁"), HistoryText.Delta("a 😀", "a 😁"));
        Assert.Equal((2, "😀", ""), HistoryText.Delta("😀😀", "😀"));
    }

    // ---- NativeHistoryTests ----

    [Fact]
    public void ActualSavesCaptureCompatibleUnicodeDeltasAndCheckpointFamiliesWhileProtectingKeptAndUnknownRecords()
    {
        const string path = "Note.md";
        var text = "---\nzerus-id: history-note\n---\n# Note\n😀 first\n";
        Write(path, text);
        Settings(true, 1);
        Assert.Equal("{\"checkpointLimit\":1,\"enabled\":true}", Read(".zerus/history-settings.json"));
        string[] states = ["😀 second", "😁 second", "👩🏽‍💻 third", "Fourth", "Fifth", "Sixth"];
        for (var index = 0; index < states.Length; index++)
        {
            var next = "---\nzerus-id: history-note\n---\n# Note\n" + states[index] + "\n";
            Save(path, next);
            text = next;
            var listing = NoteHistory.List(_root, path);
            Assert.Equal(text, NoteHistory.Read(listing.Versions[0]));
            Assert.All(listing.Versions, version => Assert.False(version.Incomplete));
            if (index == 0)
            {
                NoteHistory.KeepVersion(_root, path, listing.Versions[^1], "  Before editing \n");
            }
        }
        var snapshot = NoteHistory.List(_root, path);
        Assert.Single(snapshot.Versions, version => version.Checkpoint && !version.Kept);
        Assert.Contains(snapshot.Versions, version => version.Label == "Before editing" && version.Kept && NoteHistory.Read(version).Contains("😀 first", StringComparison.Ordinal));
        var count = Records("history-note").Count;
        var metadata = text.Replace("zerus-id: history-note\n", "zerus-id: history-note\nzerus-pinned: true\n", StringComparison.Ordinal);
        Assert.Equal("Only Zerus metadata changed.", Save(path, metadata).Skipped);
        text = metadata;
        Assert.Equal(count, Records("history-note").Count);
        var future = Encoding.UTF8.GetBytes("{\"schema\":99,\"opaque\":true}");
        WriteBytes(".zerus/history/notes/history-note/future.json", future);
        foreach (var value in new[] { "Seven", "Eight", "Nine", "Ten" })
        {
            Save(path, text += value + "\n");
        }
        snapshot = NoteHistory.List(_root, path);
        Assert.NotEmpty(snapshot.Problems);
        Assert.Equal(future, File.ReadAllBytes(Full(".zerus/history/notes/history-note/future.json")));
        Assert.True(snapshot.Versions.Count(version => version.Checkpoint && !version.Kept) > 1, "Unknown history suppresses automatic pruning");
        Settings(false, null);
        Assert.Equal("{\"checkpointLimit\":null,\"enabled\":false}", Read(".zerus/history-settings.json"));
        var disabled = Records("history-note");
        Assert.Equal("Automatic history is off for this vault.", Save(path, text + "Unrecorded edit\n").Skipped);
        Assert.Equal(disabled.Keys.Order(), Records("history-note").Keys.Order());
    }

    private static byte[] WebEntry(string id, string text, string? parent = null, string? before = null, Dictionary<string, object?>? delta = null, string time = "2026-11-01T12:00:00.000Z", List<object?>? images = null)
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema"] = N(1), ["id"] = id, ["noteId"] = "history-note", ["timestamp"] = time, ["source"] = "browser", ["originId"] = "browser-fixture",
            ["parentId"] = parent, ["depth"] = N(parent is null ? 0 : 1), ["kind"] = delta is null ? "checkpoint" : "delta", ["baseHash"] = before is null ? null : Hash(before),
            ["resultHash"] = Hash(text), ["images"] = images ?? [], ["kept"] = false, ["label"] = null,
            ["foreign"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["keep"] = true },
        };
        if (delta is not null) value["delta"] = delta;
        else value["content"] = text;
        return Encoding.UTF8.GetBytes(AppleJson.Write(value, false));
    }

    private void WriteWeb(string file, byte[] bytes) => WriteBytes(".zerus/history/notes/history-note/" + file + ".json", bytes);

    [Fact]
    public void WebDeltaBranchesCorruptChainsAndFrozenImagesRestoreWithoutLosingTodaysMetadataOrCurrentText()
    {
        const string path = "Work/Note.md";
        const string historical = "---\nzerus-id: old-id\nzerus-pinned: false\nCategory: draft\n---\n# Old title\n😀 first\n![Plot](assets/plot.png)\n";
        var changed = historical.Replace("first", "second", StringComparison.Ordinal);
        const string current = "---\r\nzerus-id: history-note\r\nzerus-pinned: true\r\nzerus-future:\r\n  nested: [keep, me] # comment\r\nCategory: approved\r\n---\r\n# Today\r\nCurrent text\r\n";
        var image = new byte[] { 137, 80, 78, 71, 5, 6 };
        var imageHash = Hash(image);
        Write(path, current);
        WriteBytes("assets/plot.png", [9]);
        WriteBytes(".zerus/history/blobs/" + imageHash, image);
        List<object?> Images() => [new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "assets/plot.png", ["hash"] = imageHash, ["extension"] = "png" }];
        WriteWeb("web-base", WebEntry("web-base", historical, images: Images()));
        var offset = historical.IndexOf("first", StringComparison.Ordinal);
        WriteWeb("web-delta", WebEntry("web-delta", changed, "web-base", historical, new(StringComparer.Ordinal) { ["start"] = N(offset), ["removed"] = "first", ["inserted"] = "second" }, "2026-11-01T12:00:01.000Z", Images()));
        WriteWeb("alternate", WebEntry("alternate", "Alternate body", time: "2026-11-01T11:00:00.000Z"));
        WriteWeb("broken", WebEntry("broken", "Unrecoverable", "missing", "Missing", new(StringComparer.Ordinal) { ["start"] = N(0), ["removed"] = "Missing", ["inserted"] = "Unrecoverable" }, "2026-11-01T10:00:00.000Z"));
        foreach (var copy in new[] { "duplicate-a", "duplicate-b" })
        {
            WriteWeb(copy, WebEntry("duplicate", "Conflicting history copy", time: "2026-11-01T09:00:00.000Z"));
        }
        var snapshot = NoteHistory.List(_root, path);
        Assert.All(snapshot.Versions.Where(version => version.Id == "duplicate"), version => Assert.True(version.Incomplete));
        Assert.Throws<HistoryException>(() => NoteHistory.Annotate(_root, path, snapshot.Versions.First(version => version.Id == "duplicate"), true, "Wrong copy"));
        var webDelta = snapshot.Versions.Single(version => version.Id == "web-delta");
        Assert.Equal(changed, NoteHistory.Read(webDelta));
        Assert.True(snapshot.Versions.Single(version => version.Id == "alternate").Alternate);
        Assert.True(snapshot.Versions.Single(version => version.Id == "broken").Incomplete);
        Assert.Contains(".zerus/history/blobs/" + imageHash, NoteHistory.Preview(webDelta), StringComparison.Ordinal);
        Settings(false, 10);
        snapshot = NoteHistory.List(_root, path);
        var revision = Metadata.ContentRevision(current);
        File.WriteAllBytes(Full(".zerus/history/blobs/" + imageHash), [99]);
        Assert.Throws<HistoryException>(() => NoteHistory.Restore(_root, path, snapshot.Versions.Single(version => version.Id == "web-delta"), revision, Origin));
        Assert.Equal(current, Read(path));
        File.WriteAllBytes(Full(".zerus/history/blobs/" + imageHash), image);
        snapshot = NoteHistory.List(_root, path);
        Assert.Throws<EditException>(() => NoteHistory.Restore(_root, path, snapshot.Versions.Single(version => version.Id == "web-delta"), "sha256:stale", Origin));
        NoteHistory.Restore(_root, path, snapshot.Versions.Single(version => version.Id == "web-delta"), revision, Origin);
        var saved = Read(path);
        Assert.Contains("# Old title\n😀 second", saved, StringComparison.Ordinal);
        Assert.Contains("Category: draft", saved, StringComparison.Ordinal);
        Assert.Contains("zerus-future:\r\n  nested: [keep, me] # comment\r\n", saved, StringComparison.Ordinal);
        var note = new AppleNote(path, saved);
        Assert.Equal("history-note", note.StableId);
        Assert.Equal("true", note.Property("zerus-pinned"));
        var after = NoteHistory.List(_root, path);
        Assert.Contains(after.Versions, version => version.Content == current);
        Assert.Contains(after.Versions, version => version.Content == saved && version.Source == "restore" && !version.Incomplete);
        Assert.Equal([9], File.ReadAllBytes(Full("assets/plot.png")));
        var restoredPath = Regex.Match(note.Body, @"!\[Plot\]\((assets/restored-[0-9a-f-]{36}\.png)\)").Groups[1].Value;
        Assert.Equal(image, File.ReadAllBytes(Full(restoredPath)));
        NoteHistory.KeepVersion(_root, path, after.Versions.Single(version => version.Id == "web-delta"), "Milestone");
        var labelled = NoteHistory.List(_root, path).Versions.Single(version => version.Id == "web-delta");
        Assert.Equal("Milestone", labelled.Label);
        Assert.True(labelled.Kept);
        var bytes = File.ReadAllBytes(Full(".zerus/history/notes/history-note/web-delta.json"));
        Assert.Contains("\"foreign\":{\"keep\":true}", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Contains("\"kept\":true,\"kind\":\"delta\",\"label\":\"Milestone\"", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void AReviewedRestoreWritesNothingUntilAppliedAndRefusesANoteChangedSinceTheReview()
    {
        const string path = "Note.md";
        const string historical = "---\nzerus-id: history-note\n---\n# Old\n![Plot](assets/plot.png)\n";
        const string current = "---\nzerus-id: history-note\nzerus-pinned: true\n---\n# Today\n";
        var image = new byte[] { 137, 80, 78, 71, 1 };
        var hash = Hash(image);
        Write(path, current);
        WriteBytes(".zerus/history/blobs/" + hash, image);
        WriteWeb("web-base", WebEntry("web-base", historical, images: [new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "assets/plot.png", ["hash"] = hash, ["extension"] = "png" }]));
        var version = NoteHistory.List(_root, path).Versions.Single();

        // The preview shows the frozen bytes, never today's file.
        var preview = NoteHistory.Preview(version);
        Assert.Contains(".zerus/history/blobs/" + hash, preview, StringComparison.Ordinal);
        Assert.Equal(image, NoteHistory.FrozenImage(_root, ".zerus/history/blobs/" + hash));
        Assert.Null(NoteHistory.FrozenImage(_root, "assets/plot.png"));
        Assert.Null(NoteHistory.FrozenImage(_root, "zerus-history-unavailable:assets/plot.png"));
        Assert.Null(NoteHistory.FrozenImage(_root, ".zerus/history/blobs/" + Hash("other")));

        var revision = Metadata.ContentRevision(current);
        var plan = NoteHistory.PrepareRestore(_root, path, version, revision);
        Assert.Equal(current, plan.Current);
        Assert.Contains("# Old", plan.Content, StringComparison.Ordinal);
        Assert.Contains("zerus-pinned: true", plan.Content, StringComparison.Ordinal);
        var file = Assert.Single(plan.Files);
        Assert.Matches(@"^assets/restored-[0-9a-f-]{36}\.png$", file.Path);
        Assert.Equal(image, file.Bytes);
        Assert.Contains("![Plot](" + file.Path + ")", plan.Content, StringComparison.Ordinal);
        Assert.Equal(current, Read(path));
        Assert.False(Directory.Exists(Full("assets")));

        Write(path, current + "Typed after the review\n");
        Assert.Throws<EditException>(() => NoteHistory.ApplyRestore(_root, plan, Origin));
        Assert.False(Directory.Exists(Full("assets")));
        Write(path, current);
        NoteHistory.ApplyRestore(_root, plan, Origin);
        Assert.Equal(plan.Content, Read(path));
        Assert.Equal(image, File.ReadAllBytes(Full(file.Path)));
    }

    [Fact]
    public void SaveLabelAndKeepCanUnkeepAVersionAndClearItsLabel()
    {
        const string path = "Note.md";
        Write(path, "---\nzerus-id: history-note\n---\n# Note\nBefore\n");
        Save(path, "---\nzerus-id: history-note\n---\n# Note\nAfter\n");
        var version = NoteHistory.List(_root, path).Versions[^1];
        NoteHistory.Annotate(_root, path, version, kept: true, "  Milestone \n");
        var kept = NoteHistory.List(_root, path).Versions.Single(entry => entry.Id == version.Id);
        Assert.True(kept.Kept);
        Assert.Equal("Milestone", kept.Label);
        NoteHistory.Annotate(_root, path, kept, kept: false, "Milestone");
        var unkept = NoteHistory.List(_root, path).Versions.Single(entry => entry.Id == version.Id);
        Assert.False(unkept.Kept);
        Assert.Equal("Milestone", unkept.Label);
        NoteHistory.Annotate(_root, path, unkept, kept: false, "   ");
        var cleared = NoteHistory.List(_root, path).Versions.Single(entry => entry.Id == version.Id);
        Assert.Null(cleared.Label);
        Assert.Contains("\"kept\":false", Encoding.UTF8.GetString(File.ReadAllBytes(Full(cleared.RecordPath!))), StringComparison.Ordinal);
    }

    [Fact]
    public void RestoreAndClearRejectChangedNotesAndKeepTheDisplacedTextAtACheckpointBoundary()
    {
        const string path = "Note.md";
        const string original = "---\nzerus-id: history-note\n---\n# Note\nBefore\n";
        const string after = "---\nzerus-id: history-note\n---\n# Note\nAfter\n";
        Write(path, original);
        Save(path, after);
        var initial = NoteHistory.List(_root, path).Versions.Single(version => version.Content == original);
        var external = after + "Outside edit\n";
        Write(path, external);
        Assert.Throws<EditException>(() => NoteHistory.Restore(_root, path, initial, Metadata.ContentRevision(after), Origin));
        Assert.Equal(external, Read(path));
        var clear = HistoryMaintenance.PrepareClearNote(_root, path);
        WriteWeb("late", WebEntry("late", "Late incoming version"));
        Assert.Throws<HistoryException>(() => HistoryMaintenance.Apply(_root, clear));
        Assert.Equal(3, Records("history-note").Count);
        HistoryMaintenance.Apply(_root, HistoryMaintenance.PrepareClearNote(_root, path));
        Assert.Empty(Records("history-note"));
        Assert.Equal(external, Read(path));
        Settings(true, 1);
        var first = external + "First new save\n";
        var second = external + "Second new save\n";
        Save(path, first);
        Save(path, second);
        var old = NoteHistory.List(_root, path).Versions.Single(version => version.Content == external);
        NoteHistory.Restore(_root, path, old, Metadata.ContentRevision(second), Origin);
        Assert.Equal(external, Read(path));
        Assert.Contains(NoteHistory.List(_root, path).Versions, version => version.Content == second);
    }

    [Fact]
    public void RecordSaveAcceptsANoteAlreadyWrittenAndRefusesOutsideEdits()
    {
        const string before = "---\nzerus-id: a\n---\n# A\nOne\n";
        Write("A.md", before + "Two\n");
        Assert.Equal(2, NoteHistory.RecordSave(_root, "A.md", before, before + "Two\n", originId: Origin).AddedVersions);
        Write("A.md", "outside");
        Assert.Throws<HistoryException>(() => NoteHistory.RecordSave(_root, "A.md", before + "Two\n", before + "Three\n", originId: Origin));
        Write("B.md", "# No id\n");
        Assert.NotNull(NoteHistory.RecordSave(_root, "B.md", "# No id\n", "# No id\nMore\n").Skipped);
        Write(".zerus/history-settings.json", "{\"enabled\":true}");
        Write("A.md", before + "Two\n");
        Assert.Equal("History settings are unsupported. The original settings are preserved.", NoteHistory.RecordSave(_root, "A.md", before + "Two\n", before + "Three\n", originId: Origin).Skipped);
    }

    // ---- NativeHistoryMaintenanceTests ----

    private string Blob(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var path = ".zerus/history/blobs/" + Hash(bytes);
        WriteBytes(path, bytes);
        return path;
    }

    private string Record(string note, string id, int ordinal, string? image = null, bool kept = false)
    {
        var text = $"# Saved {id}\nBody {ordinal}\n";
        var path = ".zerus/history/notes/" + note + "/" + id + ".json";
        List<object?> images = image is null ? [] : [new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "assets/live.png", ["hash"] = image[(image.LastIndexOf('/') + 1)..], ["extension"] = "png" }];
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema"] = N(1), ["id"] = id, ["noteId"] = note, ["timestamp"] = $"2026-11-01T12:00:{ordinal:00}.000Z", ["source"] = "desktop", ["originId"] = "fixture",
            ["parentId"] = null, ["depth"] = N(0), ["kind"] = "checkpoint", ["baseHash"] = null, ["resultHash"] = Hash(text), ["content"] = text, ["images"] = images,
            ["kept"] = kept, ["label"] = kept ? "Milestone" : null,
            ["foreign"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["retain"] = new List<object?> { N(1), N(2), N(3) } },
        };
        WriteBytes(path, Encoding.UTF8.GetBytes(AppleJson.Write(value, false)));
        return path;
    }

    [Fact]
    public void HexWindowsMatchEveryEmbeddedHashExactly()
    {
        var hash = string.Concat(Enumerable.Repeat("ab", 32));
        var longer = "0" + hash + "f";
        var windows = HistoryMaintenance.HexWindows(["blobs/" + hash + ".png", "x" + longer, hash.ToUpperInvariant(), hash[..^1]]);
        Assert.Contains(hash, windows);
        Assert.Contains(longer[..64], windows);
        Assert.Contains(longer[^64..], windows);
        Assert.Equal(3, windows.Count);
    }

    [Fact]
    public void AutomaticRetentionCollectsOnlyBlobsListedByRemovedRecords()
    {
        Settings(true, 1);
        var image = Encoding.UTF8.GetBytes("pixels");
        var stray = Blob("stray");
        WriteBytes("assets/live.png", image);
        const string header = "---\nzerus-id: blob-note\n---\n# Note\n";
        Write("Note.md", header + "![](assets/live.png)\n");
        foreach (var value in new[] { "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight" })
        {
            Save("Note.md", header + "![](assets/live.png)\n" + value + "\n");
        }
        var imageBlob = ".zerus/history/blobs/" + Hash(image);
        Assert.Contains(Records("blob-note").Values, bytes => Encoding.UTF8.GetString(bytes).Contains(Hash(image), StringComparison.Ordinal));
        var removed = 0;
        foreach (var value in new[] { "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen" })
        {
            removed += Save("Note.md", header + value + "\n").RemovedBlobs;
        }
        Assert.DoesNotContain(Records("blob-note").Values, bytes => Encoding.UTF8.GetString(bytes).Contains(Hash(image), StringComparison.Ordinal));
        Assert.False(File.Exists(Full(imageBlob)), "A blob orphaned by pruning is collected");
        Assert.Equal(1, removed);
        Assert.True(File.Exists(Full(stray)), "Unrelated blobs wait for explicit cleanup");
    }

    /// <summary>Automatic retention during saves reads this PC's recovery
    /// drafts like metadata (<c>historyRecoveryDrafts</c>): an image a draft
    /// names survives pruning, an unreadable draft keeps every image, and
    /// without drafts the orphan is collected.</summary>
    [Theory]
    [InlineData("named")]
    [InlineData("unreadable")]
    [InlineData("none")]
    public void AutomaticRetentionKeepsImagesNamedByRecoveryDraftsAndEverythingWhenADraftIsUnreadable(string draft)
    {
        Settings(true, 1);
        var image = Encoding.UTF8.GetBytes("pixels " + draft);
        WriteBytes("assets/live.png", image);
        const string header = "---\nzerus-id: draft-note\n---\n# Note\n";
        Write("Note.md", header + "![](assets/live.png)\n");
        foreach (var value in new[] { "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight" })
        {
            Save("Note.md", header + "![](assets/live.png)\n" + value + "\n");
        }
        var imageBlob = ".zerus/history/blobs/" + Hash(image);
        Assert.True(File.Exists(Full(imageBlob)));
        var folder = Path.Combine(_root + "-device", "TaskDrafts");
        Directory.CreateDirectory(folder);
        try
        {
            if (draft == "named") File.WriteAllText(Path.Combine(folder, "task.json"), "{\"notes\":\"![](.zerus/history/blobs/" + Hash(image) + ")\"}");
            if (draft == "unreadable") File.WriteAllBytes(Path.Combine(folder, "task.json"), [0x7B, 0xFF, 0xFE]);
            using (HistoryMaintenance.UseDraftFoldersForTest(folder, Path.Combine(_root + "-device", "Drafts")))
            {
                var removed = 0;
                foreach (var value in new[] { "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen" })
                {
                    removed += Save("Note.md", header + value + "\n").RemovedBlobs;
                }
                Assert.DoesNotContain(Records("draft-note").Values, bytes => Encoding.UTF8.GetString(bytes).Contains(Hash(image), StringComparison.Ordinal));
                Assert.Equal(draft == "none", !File.Exists(Full(imageBlob)));
                Assert.Equal(draft == "none" ? 1 : 0, removed);
                if (draft == "named")
                {
                    // A reviewed cleanup reads the same drafts, and refuses once they change.
                    var cleanup = HistoryMaintenance.PrepareCleanup(_root);
                    Assert.DoesNotContain(imageBlob, cleanup.RemovedBlobs);
                    File.WriteAllText(Path.Combine(folder, "later.json"), "{}");
                    Assert.Throws<HistoryException>(() => HistoryMaintenance.Apply(_root, cleanup));
                }
            }
        }
        finally
        {
            Directory.Delete(_root + "-device", recursive: true);
        }
    }

    [Fact]
    public void ImmediateVaultRetentionPrunesOrphansAndTrashWhileProtectingKeptSharedLiveRevisionAndRecoveryImages()
    {
        const string a = "---\nzerus-id: a\n---\n# A\nCurrent A\n", b = "---\nzerus-id: b\n---\n# B\nCurrent B\n", trash = "---\nzerus-id: trash\n---\n# Deleted\nCurrent trash\n";
        foreach (var (path, text) in new[] { ("A.md", a), ("B.md", b), (".trash/Deleted.md", trash) }) Write(path, text);
        WriteBytes("assets/live.png", [137, 80, 78, 71, 9]);
        var images = new[] { "kept", "shared", "obsolete", "orphan-old", "trash-old", "loose", "live", "revision", "recovery", "audit" }.ToDictionary(name => name, Blob);
        var a0 = Record("a", "a0", 0, images["kept"]);
        var keptDelta = Record("a", "kept-delta", 1, images["kept"], kept: true);
        var parentText = (string)Json(File.ReadAllBytes(Full(a0)))["content"]!;
        var delta = Json(File.ReadAllBytes(Full(keptDelta)));
        var deltaText = (string)delta["content"]!;
        delta.Remove("content");
        delta["kind"] = "delta";
        delta["depth"] = N(1);
        delta["parentId"] = "a0";
        delta["baseHash"] = Hash(parentText);
        delta["delta"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["start"] = N(0), ["removed"] = parentText, ["inserted"] = deltaText };
        WriteBytes(keptDelta, Encoding.UTF8.GetBytes(AppleJson.Write(delta, false)));
        var a1 = Record("a", "a1", 2, images["obsolete"]);
        var a2 = Record("a", "a2", 3, images["shared"]);
        var b0 = Record("b", "b0", 0, images["kept"]);
        var b1 = Record("b", "b1", 1, images["shared"]);
        var o0 = Record("orphan", "o0", 0, images["orphan-old"]);
        var o1 = Record("orphan", "o1", 1, images["shared"]);
        var t0 = Record("trash", "t0", 0, images["trash-old"]);
        var t1 = Record("trash", "t1", 1, images["shared"]);
        var encodedHash = string.Concat(Encoding.UTF8.GetBytes(images["live"][(images["live"].LastIndexOf('/') + 1)..]).Select(value => "%" + value.ToString("X2", CultureInfo.InvariantCulture)));
        var incoming = "# Incoming\n![Still used](.zerus/history/blobs/" + encodedHash + ")\n";
        Write("Incoming.md", incoming);
        var metadata = new (string Path, string Json)[]
        {
            (".zerus/revisions/notes/legacy/index.json", "{\"foreign\":\"" + images["revision"] + "\",\"schema\":99}"),
            (".zerus/native-recovery/retained.json", "{\"data\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("# Recovery\n![Image](" + images["recovery"] + ")\n")) + "\"}"),
            (".zerus/history/audit.json", "{\"receipt\":{\"content\":\"---\\nImage: \\\"" + images["audit"].Replace("/", "\\\\/", StringComparison.Ordinal) + "\\\"\\n---\\n# Audit\\n\"}}"),
            (".zerus/history-settings.json", "{\"checkpointLimit\":10,\"enabled\":true,\"foreign\":{\"keep\":true}}"),
        };
        foreach (var (path, json) in metadata) Write(path, json);
        var plan = HistoryMaintenance.PrepareSettings(_root, true, 1);
        Assert.Equal(new[] { a1, b0, o0, t0 }.Order(StringComparer.Ordinal), plan.RemovedRecords);
        Assert.Equal(new[] { "obsolete", "orphan-old", "trash-old", "loose" }.Select(name => images[name]).Order(StringComparer.Ordinal), plan.RemovedBlobs);
        Assert.Equal(0, plan.KeptRemoved);
        Assert.True(File.Exists(Full(a1)), "Review preparation must not remove versions");
        HistoryMaintenance.Apply(_root, plan);
        Assert.Equal(new[] { a0, keptDelta, a2, b1, o1, t1 }.Order(StringComparer.Ordinal),
            Directory.GetFiles(Full(".zerus/history/notes"), "*.json", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(_root, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Equal("{\"checkpointLimit\":1,\"enabled\":true,\"foreign\":{\"keep\":true}}", Read(".zerus/history-settings.json"));
        foreach (var name in new[] { "kept", "shared", "live", "revision", "recovery", "audit" }) Assert.Equal(name, Read(images[name]));
        foreach (var path in plan.RemovedBlobs) Assert.False(File.Exists(Full(path)));
        Assert.Equal(incoming, Read("Incoming.md"));
        var listing = NoteHistory.List(_root, "A.md");
        Assert.All(listing.Versions, version => Assert.False(version.Incomplete));
        // Clearing one note must keep an image still used by other histories.
        var bClear = HistoryMaintenance.PrepareClearNote(_root, "B.md");
        Assert.Empty(bClear.RemovedBlobs);
        HistoryMaintenance.Apply(_root, bClear);
        Assert.Equal("shared", Read(images["shared"]));
        // Ambiguous live identities suspend pruning on later ordinary saves too.
        Write("Duplicate.md", a);
        var prior = Directory.GetFiles(Full(".zerus/history/notes"), "*.json", SearchOption.AllDirectories).Length;
        Save("A.md", a + "New body\n");
        Assert.True(Directory.GetFiles(Full(".zerus/history/notes"), "*.json", SearchOption.AllDirectories).Length > prior);
        var clearAll = HistoryMaintenance.PrepareClearAll(_root);
        Assert.Equal(1, clearAll.KeptRemoved);
        Assert.Equal(new[] { "kept", "shared" }.Select(name => images[name]).Order(StringComparer.Ordinal), clearAll.RemovedBlobs);
        HistoryMaintenance.Apply(_root, clearAll);
        Assert.Empty(Directory.GetFiles(Full(".zerus/history/notes"), "*.json", SearchOption.AllDirectories));
        foreach (var name in new[] { "live", "revision", "recovery", "audit" }) Assert.Equal(name, Read(images[name]));
    }

    [Fact]
    public void UnsupportedHistoryProtectsImagesAndCleanupRejectsStaleReviews()
    {
        Write("Note.md", "---\nzerus-id: history-note\n---\n# Note\nCurrent\n");
        var unused = Blob("unused");
        Record("history-note", "saved", 1);
        WriteBytes(".zerus/history/notes/future/future.json", Encoding.UTF8.GetBytes("{\"schema\":99,\"future\":true}"));
        var cleanup = HistoryMaintenance.PrepareCleanup(_root);
        Assert.Empty(cleanup.RemovedBlobs);
        Assert.NotEmpty(cleanup.Warnings);
        File.Delete(Full(".zerus/history/notes/future/future.json"));
        var plan = HistoryMaintenance.PrepareCleanup(_root);
        Assert.Equal([unused], plan.RemovedBlobs);
        Write("New.md", "# Incoming\n![Keep](" + unused + ")\n");
        Assert.Throws<HistoryException>(() => HistoryMaintenance.Apply(_root, plan));
        Assert.Equal("unused", Read(unused));
        Assert.Empty(HistoryMaintenance.PrepareCleanup(_root).RemovedBlobs);
        File.Delete(Full("New.md"));
        HistoryMaintenance.Apply(_root, HistoryMaintenance.PrepareCleanup(_root));
        Assert.False(File.Exists(Full(unused)));
    }

    /// <summary>MacHistoryManagementTests: recovery drafts on this device
    /// protect the images they name, an unreadable draft protects all, and
    /// a changed capture is detected.</summary>
    [Fact]
    public void RecoveryDraftsOnThisPcProtectNamedHistoryImagesAndUnreadableDraftsProtectAll()
    {
        Write("Note.md", "# Note\nCurrent\n");
        var named = Blob("private draft image");
        var other = Blob("unused image");
        var drafts = Path.Combine(_root + "-drafts", "Drafts");
        var external = Path.Combine(_root + "-drafts", "ExternalNotes", "Drafts");
        Directory.CreateDirectory(drafts);
        Directory.CreateDirectory(external);
        try
        {
            File.WriteAllText(Path.Combine(drafts, "draft.json"), "{\"body\":\"![x](" + named + ")\"}");
            File.WriteAllText(Path.Combine(external, "other.txt"), other);
            var capture = HistoryMaintenance.CaptureDrafts([drafts, external, Path.Combine(_root + "-drafts", "Missing")]);
            Assert.Single(capture);
            var plan = HistoryMaintenance.ProtectDrafts(HistoryMaintenance.PrepareCleanup(_root), capture);
            Assert.Equal([other], plan.RemovedBlobs);
            Assert.Contains("1 history image file remains protected by recovery drafts on this PC.", plan.Warnings);
            File.WriteAllBytes(Path.Combine(external, "opaque.json"), [0xFF, 0xFE, 0x00]);
            var changed = HistoryMaintenance.CaptureDrafts([drafts, external]);
            Assert.False(HistoryMaintenance.SameDrafts(capture, changed));
            Assert.True(HistoryMaintenance.SameDrafts(changed, HistoryMaintenance.CaptureDrafts([drafts, external])));
            var opaque = HistoryMaintenance.ProtectDrafts(HistoryMaintenance.PrepareCleanup(_root), changed);
            Assert.Empty(opaque.RemovedBlobs);
            Assert.False(opaque.HasChanges);
            Assert.Contains("An unreadable recovery draft on this PC keeps all history images protected.", opaque.Warnings);
            HistoryMaintenance.Apply(_root, plan);
            Assert.Equal("private draft image", Read(named));
            Assert.False(File.Exists(Full(other)));
        }
        finally
        {
            Directory.Delete(_root + "-drafts", recursive: true);
        }
    }

    // ---- MacHistoryDifferenceTests ----

    [Fact]
    public void LineComparisonKeepsSourceAlignmentBlankLinesRepeatedLinesAndUnicodeHighlights()
    {
        foreach (var (before, after, added, removed) in new[]
        {
            ("", "First line", 1, 0), ("Only line", "", 0, 1),
            ("First\nrepeat\nrepeat\nLast\n", "First\nrepeat\nchanged\nLast\n", 1, 1),
            ("# Title\n\nCafé 🧑🏽‍💻\n", "# Title\n\n日本語 🧑🏽‍💻\n", 1, 1),
            ("Unchanged\n\n", "Unchanged\n\n", 0, 0),
        })
        {
            var report = NoteHistory.Diff(before, after);
            AssertSources(report, before, after);
            Assert.Equal(added, report.Added);
            Assert.Equal(removed, report.Removed);
        }
        var highlight = HistoryDifference.Highlight("Status: 🧑🏽‍💻 café done", "Status: 🧑🏽‍🎨 tea done");
        Assert.Equal(new HistoryHighlight("Status: ", "🧑🏽‍💻 café", " done"), highlight);
    }

    [Fact]
    public void RowHighlightsPairAChangedLineWithItsNeighbourChangedTheOtherWay()
    {
        // Added "b2" sits next to removed "b1" (the LCS prefers additions on ties): each highlights against the other.
        var report = HistoryDifference.Compare("a\nkeep b1 end\nc\nonly gone\nd", "a\nkeep b2 end\nc\nd\nnew");
        var kinds = report.Lines.Select(line => (line.Kind, line.Text, line.Before, line.After)).ToList();
        Assert.Equal(
        [
            (HistoryDifferenceKind.Same, "a", (int?)1, (int?)1),
            (HistoryDifferenceKind.Added, "keep b2 end", null, 2),
            (HistoryDifferenceKind.Removed, "keep b1 end", 2, null),
            (HistoryDifferenceKind.Same, "c", 3, 3),
            (HistoryDifferenceKind.Removed, "only gone", 4, null),
            (HistoryDifferenceKind.Same, "d", 5, 4),
            (HistoryDifferenceKind.Added, "new", null, 5),
        ], kinds);
        Assert.Equal(new HistoryHighlight("keep b", "2", " end"), HistoryDifference.RowHighlight(report, 1));
        Assert.Equal(new HistoryHighlight("keep b", "1", " end"), HistoryDifference.RowHighlight(report, 2));
        Assert.Null(HistoryDifference.RowHighlight(report, 0));
        Assert.Null(HistoryDifference.RowHighlight(report, 4));
        Assert.Null(HistoryDifference.RowHighlight(report, 6));
        Assert.Null(HistoryDifference.Counterpart(report, 99));
    }

    [Fact]
    public void LargeComparisonsRetainCommonContextAndEveryChangedLine()
    {
        var prefix = string.Join("\n", Enumerable.Range(0, 1000).Select(index => $"Before context {index}")) + "\n";
        var suffix = "\n" + string.Join("\n", Enumerable.Range(0, 1000).Select(index => $"After context {index}"));
        var localized = NoteHistory.Diff(prefix + "Original paragraph" + suffix, prefix + "Updated paragraph" + suffix);
        AssertSources(localized, prefix + "Original paragraph" + suffix, prefix + "Updated paragraph" + suffix);
        Assert.Equal((1, 1, 2000), (localized.Added, localized.Removed, localized.Lines.Count(line => line.Kind == HistoryDifferenceKind.Same)));
        var broadBefore = "Shared header\n" + string.Join("\n", Enumerable.Range(0, 600).Select(index => $"Original {index}")) + "\nShared footer";
        var broadAfter = "Shared header\n" + string.Join("\n", Enumerable.Range(0, 600).Select(index => $"Replacement {index}")) + "\nShared footer";
        var broad = NoteHistory.Diff(broadBefore, broadAfter);
        AssertSources(broad, broadBefore, broadAfter);
        Assert.Equal((600, 600, 2), (broad.Added, broad.Removed, broad.Lines.Count(line => line.Kind == HistoryDifferenceKind.Same)));
        Assert.ThrowsAny<OperationCanceledException>(() => NoteHistory.Diff(broadBefore, broadAfter, new CancellationToken(canceled: true)));
    }

    private static void AssertSources(HistoryDifferenceReport report, string before, string after)
    {
        var oldLines = before.Length == 0 ? [] : before.Split('\n');
        var newLines = after.Length == 0 ? [] : after.Split('\n');
        Assert.Equal(oldLines, report.Lines.Where(line => line.Kind != HistoryDifferenceKind.Added).Select(line => line.Text));
        Assert.Equal(newLines, report.Lines.Where(line => line.Kind != HistoryDifferenceKind.Removed).Select(line => line.Text));
        Assert.Equal(Enumerable.Range(1, oldLines.Length), report.Lines.Where(line => line.Before is not null).Select(line => line.Before!.Value));
        Assert.Equal(Enumerable.Range(1, newLines.Length), report.Lines.Where(line => line.After is not null).Select(line => line.After!.Value));
    }

    // ---- Revisions (read-only) ----

    [Fact]
    public void RevisionsListUnderTodaysTitleAndRefuseUnsyncedIndexes()
    {
        const string note = "---\nzerus-id: rev-note\nzerus-revision-transaction: token-1\n---\n# Today\nCurrent body\n";
        Write("Note.md", note);
        Write(".zerus/revisions/notes/rev-note/index.json",
            "{\"commitToken\":\"token-1\",\"currentId\":\"two\",\"nextNumber\":4,\"noteId\":\"rev-note\",\"revisions\":["
            + "{\"content\":\"---\\nzerus-id: rev-note\\n---\\n# Old\\nFirst body\\n\",\"createdAt\":\"2026-10-01T10:00:00.000Z\",\"id\":\"one\",\"number\":1},"
            + "{\"content\":\"x\",\"createdAt\":\"2026-10-02T10:00:00.000Z\",\"id\":\"two\",\"number\":2},"
            + "{\"content\":\"gone\",\"createdAt\":\"2026-10-03T10:00:00.000Z\",\"deletedAt\":\"2026-10-04T10:00:00Z\",\"id\":\"three\",\"number\":3}],\"schema\":1}");
        var listing = NoteHistory.List(_root, "Note.md");
        Assert.Null(listing.RevisionIssue);
        Assert.Equal(["v1", "v2 · current"], listing.Revisions.Select(entry => entry.Title));
        Assert.Equal("---\nzerus-id: rev-note\nzerus-revision-transaction: token-1\n---\n# Today\nFirst body\n", NoteHistory.Read(listing.Revisions[0]));
        Assert.Equal(note, NoteHistory.Read(listing.Revisions[1]));
        Write("Note.md", note.Replace("token-1", "token-2", StringComparison.Ordinal));
        Assert.Contains("still syncing", NoteHistory.List(_root, "Note.md").RevisionIssue, StringComparison.Ordinal);
    }

    // ---- Real Apple-written history (local only) ----

    [Fact]
    public void RealAppleHistoryRoundTripsAndListsFromACopy()
    {
        const string vault = @"F:\iCloudDrive\Zerus";
        Assert.SkipUnless(Directory.Exists(Path.Combine(vault, ".zerus", "history", "notes")), "No local Apple vault with history.");
        var copy = Path.Combine(Path.GetTempPath(), $"zerus-history-real-{Guid.CreateVersion7()}");
        try
        {
            CopyDirectory(Path.Combine(vault, ".zerus", "history"), Path.Combine(copy, ".zerus", "history"));
            var folders = Directory.GetDirectories(Path.Combine(copy, ".zerus", "history", "notes")).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            // Exact bytes: every compact (Apple-written) record re-serializes identically.
            int compact = 0, identical = 0, refused = 0;
            foreach (var file in Directory.GetFiles(Path.Combine(copy, ".zerus", "history", "notes"), "*.json", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(file);
                if (bytes.Length < 2 || bytes[0] != '{' || bytes[1] != '"') continue;
                compact++;
                try
                {
                    if (bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(AppleJson.Write(AppleJson.Parse(bytes), false)))) identical++;
                }
                catch (AppleJsonUnsupportedException)
                {
                    refused++;
                }
            }
            Assert.Equal(compact - refused, identical);
            // Copy a few notes that have history and list it.
            var copied = new List<string>();
            foreach (var path in Vault.ListMarkdownPaths(vault))
            {
                if (copied.Count >= 25) break;
                if (path.StartsWith(".trash/", StringComparison.Ordinal)) continue;
                string text;
                try
                {
                    text = VaultFiles.ReadText(Path.Combine(vault, path));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    continue;
                }
                if (new AppleNote(path, text).StableId is not { } id || !folders.Contains(id)) continue;
                var target = Path.Combine(copy, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, NoteEdit.Utf8.GetBytes(text));
                copied.Add(path);
            }
            Assert.NotEmpty(copied);
            int versions = 0, readable = 0, incomplete = 0, problems = 0, alternate = 0;
            foreach (var path in copied)
            {
                var listing = NoteHistory.List(copy, path);
                Assert.Null(listing.HistoryIssue);
                problems += listing.Problems.Count;
                foreach (var version in listing.Versions)
                {
                    versions++;
                    if (version.Incomplete) incomplete++;
                    if (version.Alternate) alternate++;
                    if (version.Content is { } content)
                    {
                        readable++;
                        Assert.Equal((string)Json(File.ReadAllBytes(Path.Combine(copy, version.RecordPath!)))["resultHash"]!, Hash(content));
                        if (version.ParentId is not null && listing.Versions.Count(other => other.Id == version.ParentId) == 1)
                        {
                            NoteHistory.Diff(NoteHistory.Read(NoteHistory.Parent(listing, version)!), content);
                        }
                    }
                }
            }
            // A Windows save on top of Apple history chains to the latest version.
            var sample = copied[0];
            var current = VaultFiles.ReadText(Path.Combine(copy, sample));
            var save = NoteHistory.SaveNote(copy, sample, current + "\nWindows edit\n", Metadata.ContentRevision(current), originId: Origin).History;
            var after = NoteHistory.List(copy, sample);
            Assert.Equal(current + "\nWindows edit\n", NoteHistory.Read(after.Versions[0]));
            Assert.Equal("desktop", after.Versions[0].Source);
            _output.WriteLine($"compact records {compact}, byte-identical {identical}, refused {refused}; notes {copied.Count}, versions {versions}, readable {readable}, incomplete {incomplete}, alternate {alternate}, problems {problems}; windows save added {save.AddedVersions} removed {save.RemovedVersions} skipped {save.Skipped ?? "-"}");
        }
        finally
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(source)) CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }
}
