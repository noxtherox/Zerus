using System.Globalization;
using System.Text;

namespace Zerus.Core.History;

/// <summary>
/// Automatic version history shared with the Mac and iPhone apps
/// (<c>NativeHistory</c>, <c>VaultFiles.includingAutomaticHistory</c>,
/// <c>prepareHistory</c>/<c>applyHistory</c> in
/// native-ios/Sources/NativeHistory.swift) and the web app
/// (src/lib/note-history.ts).
/// <para>
/// Every save that changes more than <c>zerus-*</c> metadata adds one record
/// to <c>.zerus/history/notes/&lt;zerus-id&gt;/&lt;uuid&gt;.json</c>: every third
/// depth a full checkpoint, otherwise a UTF-16 delta from its parent. The
/// first recorded save also writes the prior text as a “History started”
/// checkpoint. Images the version shows are frozen as
/// <c>.zerus/history/blobs/&lt;sha256&gt;</c>. Like the Apple apps there is no
/// time-based coalescing at this layer: the editor's autosave cadence
/// (800 ms after typing stops on the Mac) decides how often versions are
/// added, and retention keeps the newest <c>checkpointLimit</c> unkept
/// checkpoint families per note.
/// </para>
/// </summary>
public static class NoteHistory
{
    /// <summary>The <c>source</c> this app records for its own saves. The
    /// web/Tauri Windows app writes <c>desktop</c> too; Mac and iPhone saves
    /// are <c>mobile</c>.</summary>
    public const string DesktopSource = "desktop";

    public const string RestoreSource = "restore";

    /// <summary>Records history for a save of <paramref name="notePath"/> from
    /// <paramref name="before"/> to <paramref name="after"/>, exactly as the
    /// Apple apps do inside their save transaction. Call it before writing
    /// the note (the Apple order: history first, then the note) or right
    /// after; the note on disk must hold one of the two texts.
    /// <para>History is best-effort for ordinary saves: unreadable or
    /// unsupported history is reported in <see cref="HistorySaveResult.Skipped"/>
    /// and never blocks the save. Throws <see cref="HistoryException"/> only
    /// when the note on disk is neither text (an outside edit).</para></summary>
    public static HistorySaveResult RecordSave(string root, string notePath, string before, string after, string source = DesktopSource, string? label = null, string? originId = null)
    {
        try
        {
            return Record(root, notePath, before, after, source, label, originId ?? HistoryOrigin.Id, acceptWritten: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryUnsupportedException)
        {
            return HistorySaveResult.Skip(error.Message);
        }
    }

    /// <summary>Saves a note the way the Apple apps do: records history
    /// for the change, then writes the note atomically. Refuses with
    /// <see cref="EditException"/> when the note changed since
    /// <paramref name="expectedRevision"/> was read. Returns the new
    /// revision and what history did.</summary>
    public static (string Revision, HistorySaveResult History) SaveNote(string root, string notePath, string content, string expectedRevision, string source = DesktopSource, string? originId = null)
    {
        var full = HistoryFiles.Full(root, notePath);
        var current = VaultFiles.ReadText(full);
        var actual = Metadata.ContentRevision(current);
        if (actual != expectedRevision)
        {
            throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: actual);
        }
        HistorySaveResult history;
        try
        {
            history = RecordSave(root, notePath, current, content, source, null, originId);
        }
        catch (HistoryException error)
        {
            history = HistorySaveResult.Skip(error.Message);
        }
        return (NoteEdit.AtomicWrite(full, content, expectedRevision), history);
    }

    /// <summary>The note's automatic versions (newest first) and deliberate
    /// revisions, as the Mac recovery window shows them.</summary>
    public static HistoryListing List(string root, string notePath)
    {
        var bytes = HistoryFiles.Read(root, notePath) ?? throw new HistoryException("The note no longer exists.");
        var text = HistoryFiles.Decode(bytes) ?? throw new HistoryException("The note is not UTF-8.");
        var note = new AppleNote(notePath, text);
        var settings = HistorySettings.Default;
        string? historyIssue = null;
        var versions = new List<HistoryEntry>();
        var problems = new List<string>();
        try
        {
            var state = HistoryFiles.State(root, notePath);
            settings = new HistorySettings(state.Configuration.Enabled, state.Configuration.Limit);
            problems.AddRange(state.Problems);
            versions.AddRange(state.Versions.Select(version => Entry(notePath, version)));
            if (state.NoteId is null)
            {
                historyIssue = "This note has no zerus-id yet, so it has no automatic history.";
            }
        }
        catch (Exception error) when (error is HistoryException or IOException or UnauthorizedAccessException)
        {
            historyIssue = error.Message;
        }
        var revisions = HistoryRevisions.Load(root, note, out var revisionIssue);
        return new HistoryListing
        {
            NotePath = notePath, NoteId = note.StableId, Versions = versions, Revisions = revisions, Problems = problems,
            HistoryIssue = historyIssue, RevisionIssue = revisionIssue, Settings = settings,
        };
    }

    /// <summary>The saved text of a version.</summary>
    public static string Read(HistoryEntry entry) =>
        entry.Content ?? throw new HistoryException("This version has an incomplete parent chain.");

    /// <summary><c>historyPreview</c>: the saved text with captured images
    /// pointing at their frozen <c>.zerus/history/blobs/&lt;hash&gt;</c> bytes
    /// and uncaptured relative images at <c>zerus-history-unavailable:</c>,
    /// so a preview never shows today's file as historical.</summary>
    public static string Preview(HistoryEntry entry)
    {
        var content = Read(entry);
        if (entry.Kind == HistoryEntryKind.Revision)
        {
            return content;
        }
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in entry.Images)
        {
            if (image.GetValueOrDefault("path") is string path && image.GetValueOrDefault("hash") is string hash && HistoryText.IsHash(hash))
            {
                paths[path] = HistoryText.BlobsFolder + hash;
            }
        }
        var note = new AppleNote("Note.md", content);
        var edits = new List<(MoveLink, string)>();
        foreach (var link in HistoryText.ImageLinks(note.Body))
        {
            if (paths.TryGetValue(link.Value, out var frozen))
            {
                edits.Add((link, frozen));
            }
            else if (!HistoryText.HasScheme(link.Value))
            {
                edits.Add((link, "zerus-history-unavailable:" + AppleText.PercentEncode(link.Value, UrlPathAllowed)));
            }
        }
        return note.Header + MoveMarkdown.Replacing(note.Body, edits);
    }

    private static bool UrlPathAllowed(Rune rune) =>
        rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || "-._~!$&'()*+,;=:@/".Contains((char)rune.Value, StringComparison.Ordinal));

    /// <summary><c>NativeHistory.stripped</c>, for “hide internal properties”
    /// comparisons.</summary>
    public static string Stripped(string text) => HistoryText.Stripped(text);

    /// <summary>Line comparison (<c>MacHistoryDifference.compare</c>).</summary>
    public static HistoryDifferenceReport Diff(string before, string after, CancellationToken cancellation = default) =>
        HistoryDifference.Compare(before, after, cancellation);

    /// <summary>The automatic version a version was saved after, for
    /// “Compare with parent”; null for the first version.</summary>
    public static HistoryEntry? Parent(HistoryListing listing, HistoryEntry entry)
    {
        if (entry.ParentId is not { } id)
        {
            return null;
        }
        var matches = listing.Versions.Where(version => version.Id == id).ToList();
        return matches.Count == 1 ? matches[0] : throw new HistoryException("Parent version unavailable. Restore the missing or incomplete parent record to compare these versions. Its saved data is preserved.");
    }

    /// <summary>Restores an automatic version (<c>prepareHistory(.restore)</c>
    /// + <c>applyHistory</c>): its text with today's <c>zerus-*</c> metadata,
    /// frozen images copied to <c>assets/restored-&lt;uuid&gt;.&lt;ext&gt;</c>, and
    /// a <c>restore</c> history version recorded even when automatic history
    /// is off (keeping the displaced text). Returns the note's new revision.</summary>
    public static string Restore(string root, string notePath, HistoryEntry entry, string expectedRevision, string? originId = null)
    {
        if (entry.Kind != HistoryEntryKind.Automatic)
        {
            throw new HistoryException("Revisions are restored with “Make current” in Zerus on Mac or iPhone; Windows can't change revisions yet.");
        }
        var state = HistoryFiles.State(root, notePath);
        Expect(state, expectedRevision);
        if (state.Unreadable.Count > 0)
        {
            throw new HistoryException("Some history files for this note could not be read and may still be downloading. Try again once they finish syncing.");
        }
        var version = Single(state, entry);
        if (state.Note.Trashed || version.Incomplete || version.Content is not { } restored)
        {
            throw new HistoryException("This version has missing text or image data and cannot be restored. Its records are preserved.");
        }
        RequireUniqueIdentity(root, state);
        var copies = new List<(string Path, byte[] Bytes)>();
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in version.Images)
        {
            if (image.GetValueOrDefault("path") is not string path || image.GetValueOrDefault("hash") is not string hash || !HistoryText.IsHash(hash))
            {
                throw new HistoryException("An image snapshot is incomplete.");
            }
            if (HistoryFiles.Read(root, HistoryText.BlobsFolder + hash) is not { } bytes || HistoryText.Hash(bytes) != hash)
            {
                throw new HistoryException("An image snapshot changed or is still syncing. Reload before restoring.");
            }
            var extension = image.GetValueOrDefault("extension") is string ext && HistoryText.Extension("x." + ext) == ext ? ext : "bin";
            var target = "assets/restored-" + Guid.NewGuid().ToString("D") + "." + extension;
            copies.Add((target, bytes));
            replacements[path] = target;
        }
        var historical = new AppleNote(notePath, restored);
        restored = historical.Header + MoveMarkdown.Replacing(historical.Body, HistoryText.ImageLinks(historical.Body)
            .Where(link => replacements.ContainsKey(link.Value)).Select(link => (link, replacements[link.Value])));
        var content = HistoryText.PreservingMetadata(restored, state.Note.Content);
        foreach (var (path, bytes) in copies)
        {
            HistoryFiles.Replace(root, path, null, bytes);
        }
        Record(root, notePath, state.Note.Content, content, RestoreSource, null, originId ?? HistoryOrigin.Id, acceptWritten: false);
        return NoteEdit.AtomicWrite(HistoryFiles.Full(root, notePath), content, expectedRevision);
    }

    /// <summary>Keeps a version (exempt from retention) under an optional
    /// label: “Save label &amp; keep” (<c>prepareHistory(.update)</c>).</summary>
    public static void KeepVersion(string root, string notePath, HistoryEntry entry, string? label) =>
        Annotate(root, notePath, entry, kept: true, label ?? string.Empty);

    /// <summary>Sets a version's Keep flag and label, preserving every other
    /// field of its record (including fields from newer apps).</summary>
    public static void Annotate(string root, string notePath, HistoryEntry entry, bool kept, string label)
    {
        if (entry.Kind != HistoryEntryKind.Automatic)
        {
            throw new HistoryException("Only automatic versions can be kept or labelled.");
        }
        var state = HistoryFiles.State(root, notePath);
        if (state.Unreadable.Count > 0)
        {
            throw new HistoryException("Some history files for this note could not be read and may still be downloading. Try again once they finish syncing.");
        }
        if (state.Versions.Count(version => version.Id == entry.Id) != 1)
        {
            throw new HistoryException("This history identity is missing or ambiguous. Its original records are preserved.");
        }
        var version = Single(state, entry);
        RequireUniqueIdentity(root, state);
        var value = (Dictionary<string, object?>)AppleJson.Clone(version.Object)!;
        value["kept"] = kept;
        var trimmed = AppleText.TrimWhitespaceAndNewlines(label);
        value["label"] = trimmed.Length == 0 ? null : trimmed;
        HistoryFiles.Replace(root, version.Path, version.Bytes, HistoryFiles.Json(value));
    }

    public static HistorySettings ReadSettings(string root)
    {
        var configuration = HistoryFiles.Configuration(root);
        return new HistorySettings(configuration.Enabled, configuration.Limit);
    }

    private static void Expect(HistoryState state, string expectedRevision)
    {
        var actual = Metadata.ContentRevision(state.Note.Content);
        if (actual != expectedRevision)
        {
            throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: actual);
        }
    }

    private static HistoryRecord Single(HistoryState state, HistoryEntry entry)
    {
        var matches = state.Versions.Where(version => version.Id == entry.Id).ToList();
        if (matches.Count != 1 || !HistoryFiles.Same(matches[0].Bytes, entry.RecordBytes))
        {
            throw new HistoryException("History changed. Reload it before continuing.");
        }
        return matches[0];
    }

    private static void RequireUniqueIdentity(string root, HistoryState state)
    {
        if (state.NoteId is { } id && HistoryFiles.NotesWithIdentity(root, id) > 1)
        {
            throw new HistoryException("History changed or this note has a duplicate identity. Reload before continuing.");
        }
    }

    private static HistoryEntry Entry(string notePath, HistoryRecord version) => new()
    {
        Kind = HistoryEntryKind.Automatic, NotePath = notePath, Id = version.Id, ParentId = version.ParentId,
        Timestamp = version.Timestamp, Date = HistoryText.ParseDate(version.Timestamp), Source = version.Source,
        Kept = version.Kept, Label = version.Label, Checkpoint = version.Checkpoint, Depth = version.Depth,
        Alternate = version.Alternate, Incomplete = version.Incomplete, Content = version.Content,
        RecordPath = version.Path, RecordBytes = version.Bytes, Images = version.Images,
    };

    /// <summary>Port of <c>includingAutomaticHistory</c> for one note change
    /// without external observations.</summary>
    internal static HistorySaveResult Record(string root, string notePath, string before, string after, string source, string? label, string origin, bool acceptWritten)
    {
        var restore = source == RestoreSource;
        if (!notePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || notePath.StartsWith(".zerus/history/", StringComparison.Ordinal))
        {
            return HistorySaveResult.Skip("Only Markdown notes have history.");
        }
        if (new AppleNote(notePath, after).StableId is not { } noteId || !HistoryText.Identity(noteId))
        {
            return HistorySaveResult.Skip("The note has no supported zerus-id.");
        }
        if (HistoryText.SwiftEquals(HistoryText.Stripped(before), HistoryText.Stripped(after)))
        {
            return HistorySaveResult.Skip("Only Zerus metadata changed.");
        }
        HistoryState state;
        try
        {
            state = HistoryFiles.State(root, notePath, noteId);
        }
        catch (Exception error) when (!restore && (HistoryFiles.Unreadable(error) || error is HistoryException))
        {
            return HistorySaveResult.Skip(error.Message);
        }
        if (!state.Configuration.Enabled && !restore)
        {
            return HistorySaveResult.Skip("Automatic history is off for this vault.");
        }
        if (!HistoryText.SwiftEquals(state.Note.Content, before) && !(acceptWritten && HistoryText.SwiftEquals(state.Note.Content, after)))
        {
            throw new HistoryException(notePath + " changed outside Zerus. Reload before saving history.");
        }
        var additions = new List<(string Path, byte[]? Before, byte[]? After)>();
        var blobs = new HashSet<string>(StringComparer.Ordinal);
        List<object?> Images(string text)
        {
            var references = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<object?>();
            foreach (var link in HistoryText.ImageLinks(new AppleNote(notePath, text).Body))
            {
                if (!references.Add(link.Value) || HistoryText.HasScheme(link.Value))
                {
                    continue;
                }
                var extension = HistoryText.Extension(link.Value);
                var location = VaultFiles.ResourceCandidates(link.Value, notePath, root).FirstOrDefault(File.Exists);
                if (location is null)
                {
                    result.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = link.Value, ["hash"] = null, ["extension"] = extension });
                    continue;
                }
                var data = File.ReadAllBytes(location);
                var hash = HistoryText.Hash(data);
                var path = HistoryText.BlobsFolder + hash;
                var existing = HistoryFiles.Read(root, path);
                if (existing is not null && HistoryText.Hash(existing) != hash)
                {
                    throw new HistoryException("A history image blob is corrupt. Its data is preserved.");
                }
                if (blobs.Add(path)) additions.Add((path, existing, existing ?? data));
                result.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = link.Value, ["hash"] = hash, ["extension"] = extension });
            }
            return result;
        }
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var beforeHash = HistoryText.Hash(before);
        var parent = state.Versions.FirstOrDefault(version => version.Hash == beforeHash && version.Content is not null);
        HistoryRecord Entry(string text, string id, string? parentId, int depth, string time, bool baseline)
        {
            var checkpoint = depth % 3 == 0;
            var entryLabel = baseline ? "History started" : label;
            var value = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["schema"] = Number(1), ["id"] = id, ["noteId"] = noteId, ["timestamp"] = time, ["source"] = source, ["originId"] = origin,
                ["parentId"] = parentId, ["depth"] = Number(depth), ["kind"] = checkpoint ? "checkpoint" : "delta",
                ["baseHash"] = checkpoint ? null : beforeHash, ["resultHash"] = HistoryText.Hash(text), ["images"] = Images(text),
                ["kept"] = false, ["label"] = entryLabel,
            };
            if (checkpoint)
            {
                value["content"] = text;
            }
            else
            {
                var (start, removed, inserted) = HistoryText.Delta(before, text);
                value["delta"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["start"] = Number(start), ["removed"] = removed, ["inserted"] = inserted };
            }
            var bytes = HistoryFiles.Json(value);
            var path = HistoryText.NotesFolder + noteId + "/" + id + ".json";
            additions.Add((path, null, bytes));
            return new HistoryRecord
            {
                Path = path, Bytes = bytes, Object = value, Id = id, ParentId = parentId, Timestamp = time, Source = source,
                Label = entryLabel, Checkpoint = checkpoint, Depth = depth, Hash = HistoryText.Hash(text), Content = text,
            };
        }
        int added = 0, removedCount = 0, removedBlobs = 0;
        var created = parent is null;
        try
        {
            parent ??= Entry(before, Guid.NewGuid().ToString("D"), null, 0, HistoryText.Timestamp(now), baseline: true);
            var parentDate = HistoryText.ParseDate(parent.Timestamp) ?? now;
            var nextTime = parentDate.AddMilliseconds(1) > now ? parentDate.AddMilliseconds(1) : now;
            var next = Entry(after, Guid.NewGuid().ToString("D"), parent.Id, parent.Depth + 1, HistoryText.Timestamp(nextTime), baseline: false);
            var removedRecords = new List<HistoryRecord>();
            if (state.Configuration.Limit is { } limit && state.Problems.Count == 0 && !state.Versions.Any(version => version.Incomplete))
            {
                var all = state.Versions.Concat(created ? [parent] : []).Append(next).ToList();
                var pruned = HistoryText.PrunedPaths(all, limit, restore ? [parent.Id] : []);
                if (pruned.Count > 0 && HistoryFiles.NotesWithIdentity(root, noteId) <= 1)
                {
                    removedRecords = state.Versions.Where(version => pruned.Contains(version.Path)).ToList();
                }
            }
            // Publish image blobs and records before anything is removed.
            foreach (var (path, previous, bytes) in additions)
            {
                HistoryFiles.Replace(root, path, previous, bytes);
                if (path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal)) added++;
            }
            foreach (var record in removedRecords)
            {
                HistoryFiles.Replace(root, record.Path, record.Bytes, null);
                removedCount++;
            }
            if (removedRecords.Count > 0)
            {
                removedBlobs = HistoryMaintenance.CollectAfterRetention(root, removedRecords.Select(record => record.Bytes));
            }
        }
        catch (Exception error) when (!restore && error is HistoryException)
        {
            throw new HistoryUnsupportedException(error.Message);
        }
        return new HistorySaveResult(added, removedCount, removedBlobs, null);
    }

    internal static AppleJsonNumber Number(int value) => new(value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>A save whose history could not be written; the save itself
/// goes ahead.</summary>
internal sealed class HistoryUnsupportedException(string message) : Exception(message);
