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

    /// <summary>Records history for a change of <paramref name="notePath"/>
    /// from <paramref name="before"/> to <paramref name="after"/> that is
    /// not part of a journaled change (prefer
    /// <see cref="VaultTransaction.ApplyRecordingHistory"/>, which records it
    /// in the same journal as the note, as the Apple apps do). The history
    /// files themselves are still written as one journaled change. The note
    /// on disk must hold one of the two texts.
    /// <para>History is best-effort for ordinary saves: unreadable or
    /// unsupported history is reported in <see cref="HistorySaveResult.Skipped"/>
    /// and never blocks the save. Throws <see cref="HistoryException"/> only
    /// when the note on disk is neither text (an outside edit).</para></summary>
    public static HistorySaveResult RecordSave(string root, string notePath, string before, string after, string source = DesktopSource, string? label = null, string? originId = null)
    {
        try
        {
            var prepared = Prepare(root, notePath, before, after, source, label, originId ?? HistoryOrigin.Id, acceptWritten: true, []);
            if (prepared.Skipped is { } reason)
            {
                return HistorySaveResult.Skip(reason);
            }
            var (changes, validate, blobs) = HistoryMaintenance.IncludingRetentionCleanup(root, prepared.Changes);
            VaultTransaction.Apply(root, changes, validate);
            return new HistorySaveResult(prepared.Added, prepared.Removed, blobs, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryUnsupportedException or NoteOperationException)
        {
            return HistorySaveResult.Skip(error.Message);
        }
    }

    /// <summary>Saves a note the way the Apple apps do (<c>VaultFiles.write</c>):
    /// a note with a <c>zerus-id</c> is written in one journaled change
    /// together with its history records, image blobs and retention
    /// (<c>applyTransaction</c> → <c>includingAutomaticHistory</c>); a note
    /// without one is written atomically. Refuses with
    /// <see cref="EditException"/> when the note changed since
    /// <paramref name="expectedRevision"/> was read. Returns the new
    /// revision and what history did.</summary>
    public static (string Revision, HistorySaveResult History) SaveNote(string root, string notePath, string content, string expectedRevision, string source = DesktopSource, string? originId = null)
    {
        var full = HistoryFiles.Full(root, notePath);
        var bytes = File.ReadAllBytes(full);
        var actual = Metadata.ContentRevision(NoteEdit.Utf8.GetString(bytes));
        if (actual != expectedRevision)
        {
            throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: actual);
        }
        if (new AppleNote(notePath, content).StableId is null)
        {
            return (NoteEdit.AtomicWrite(full, content, expectedRevision), HistorySaveResult.Skip("The note has no supported zerus-id."));
        }
        try
        {
            var history = VaultTransaction.ApplyRecordingHistory(root, [new FileChange(notePath, bytes, NoteEdit.Utf8.GetBytes(content))], null, source, originId);
            return (Metadata.ContentRevision(content), history);
        }
        catch (NoteOperationException error)
        {
            var now = File.Exists(full) ? Metadata.ContentRevision(VaultFiles.ReadText(full)) : null;
            if (now != expectedRevision)
            {
                throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: now);
            }
            throw new IOException(error.Message, error);
        }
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
    public static string Restore(string root, string notePath, HistoryEntry entry, string expectedRevision, string? originId = null) =>
        ApplyRestore(root, PrepareRestore(root, notePath, entry, expectedRevision), originId);

    /// <summary><c>prepareHistory(.restore)</c>: the reviewed result of a
    /// restore (the Mac's “Review restore…”) without writing anything: the
    /// current note, the text after confirmation and the image snapshots it
    /// will copy into <c>assets/</c>.</summary>
    public static HistoryRestorePlan PrepareRestore(string root, string notePath, HistoryEntry entry, string expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind != HistoryEntryKind.Automatic)
        {
            throw new HistoryException("Revisions are restored with “Make current”.");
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
        var copies = new List<HistoryRestoreFile>();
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
            copies.Add(new HistoryRestoreFile(target, bytes));
            replacements[path] = target;
        }
        var historical = new AppleNote(notePath, restored);
        restored = historical.Header + MoveMarkdown.Replacing(historical.Body, HistoryText.ImageLinks(historical.Body)
            .Where(link => replacements.ContainsKey(link.Value)).Select(link => (link, replacements[link.Value])));
        return new HistoryRestorePlan
        {
            NotePath = notePath, Entry = entry, ExpectedRevision = expectedRevision, Current = state.Note.Content,
            Content = HistoryText.PreservingMetadata(restored, state.Note.Content), Files = copies,
        };
    }

    /// <summary><c>applyHistory</c> for a reviewed restore. Refuses with
    /// <see cref="EditException"/> when the note changed since the review and
    /// with <see cref="HistoryException"/> when the version's record did.
    /// Returns the note's new revision.</summary>
    public static string ApplyRestore(string root, HistoryRestorePlan plan, string? originId = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var state = HistoryFiles.State(root, plan.NotePath);
        Expect(state, plan.ExpectedRevision);
        if (state.Unreadable.Count > 0)
        {
            throw new HistoryException("Some history files for this note could not be read and may still be downloading. Try again once they finish syncing.");
        }
        _ = Single(state, plan.Entry);
        RequireUniqueIdentity(root, state);
        // One journal owns the frozen blobs (read-only), the restored image
        // copies, the restore version and the note, so an interruption can
        // never leave orphaned assets/restored-* files.
        var changes = new List<FileChange>();
        foreach (var file in plan.Files)
        {
            var blob = HistoryText.BlobsFolder + HistoryText.Hash(file.Bytes);
            if (!changes.Any(change => change.Path == blob)) changes.Add(new FileChange(blob, file.Bytes, file.Bytes));
        }
        changes.AddRange(plan.Files.Select(file => new FileChange(file.Path, null, file.Bytes)));
        changes.Add(new FileChange(plan.NotePath, state.NoteBytes, NoteEdit.Utf8.GetBytes(plan.Content)));
        VaultTransaction.ApplyRecordingHistory(root, changes, null, RestoreSource, originId);
        return Metadata.ContentRevision(plan.Content);
    }

    /// <summary>The frozen bytes a <see cref="Preview"/> image points at
    /// (<c>.zerus/history/blobs/&lt;sha256&gt;</c>), only while they still
    /// match their hash; null for anything else, including
    /// <c>zerus-history-unavailable:</c> references.</summary>
    public static byte[]? FrozenImage(string root, string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!reference.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal)) return null;
        var hash = reference[HistoryText.BlobsFolder.Length..];
        if (!HistoryText.IsHash(hash)) return null;
        try
        {
            return HistoryFiles.Read(root, reference) is { } bytes && HistoryText.Hash(bytes) == hash ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HistoryException)
        {
            return null;
        }
    }

    /// <summary>Keeps a version (exempt from retention) under an optional
    /// label: “Save label &amp; keep” (<c>prepareHistory(.update)</c>).</summary>
    public static void KeepVersion(string root, string notePath, HistoryEntry entry, string? label) =>
        Annotate(root, notePath, entry, kept: true, label ?? string.Empty);

    /// <summary>“Save label &amp; keep”: sets a version's Keep flag (clearing
    /// it un-keeps the version, so retention may remove it again) and its
    /// label (blank removes it), preserving every other field of its record
    /// (including fields from newer apps).</summary>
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

    /// <summary><c>includingAutomaticHistory</c> (native-ios/Sources/NativeHistory.swift):
    /// <paramref name="original"/> plus, for every rewritten Markdown note
    /// (it exists before and after, outside <c>.zerus/history</c>) whose text
    /// changed in more than its <c>zerus-*</c> keys, its new history records,
    /// image blobs, retention deletions and the read-only dependencies
    /// (settings, existing records, linked images) the journal checks.
    /// Images a change in <paramref name="original"/> replaces are frozen
    /// with each side's bytes. History and blobs are published first, then
    /// notes. Created and removed files get no history, as on the Apple apps.
    /// <para>History is best-effort except for a restore: a note whose
    /// history cannot be prepared keeps its change and records nothing
    /// (<see cref="HistorySaveResult.Skipped"/>).</para></summary>
    internal static (List<FileChange> Changes, HistorySaveResult Result) IncludingAutomaticHistory(string root, IReadOnlyList<FileChange> original, string source, string origin, IReadOnlyDictionary<string, string>? labels = null)
    {
        var restore = source == RestoreSource;
        var result = original.ToList();
        int added = 0, removed = 0;
        string? skipped = null;
        foreach (var change in original)
        {
            if (!change.Writes || change.Before is null || change.After is null || !Markdown(change.Path)
                || change.Path.StartsWith(".zerus/history/", StringComparison.Ordinal)
                || HistoryFiles.Decode(change.Before) is not { } before || HistoryFiles.Decode(change.After) is not { } after)
            {
                continue;
            }
            PreparedHistory prepared;
            try
            {
                prepared = Prepare(root, change.Path, before, after, source, labels?.GetValueOrDefault(change.Path), origin, acceptWritten: false, original);
            }
            catch (Exception error) when (!restore && error is HistoryException or HistoryUnsupportedException or IOException or UnauthorizedAccessException)
            {
                skipped ??= error.Message;
                continue;
            }
            if (prepared.Skipped is { } reason)
            {
                skipped ??= reason;
                continue;
            }
            var merged = result.ToList();
            try
            {
                Merge(merged, prepared.Changes);
            }
            catch (HistoryException error) when (!restore)
            {
                skipped ??= error.Message;
                continue;
            }
            result = merged;
            added += prepared.Added;
            removed += prepared.Removed;
        }
        // Publish image blobs and history first, then note pointers.
        var ordered = result.Where(change => !Markdown(change.Path)).Concat(result.Where(change => Markdown(change.Path))).ToList();
        return (ordered, new HistorySaveResult(added, removed, 0, added == 0 ? skipped : null));
    }

    private static bool Markdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds history files to a prepared change. A path already in
    /// it must be the same change, or a read-only check of the same bytes
    /// that the addition replaces.</summary>
    internal static void Merge(List<FileChange> result, IEnumerable<FileChange> additions)
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < result.Count; i++) index.TryAdd(result[i].Path, i);
        foreach (var item in additions)
        {
            if (!index.TryGetValue(item.Path, out var at))
            {
                index[item.Path] = result.Count;
                result.Add(item);
            }
            else if (!HistoryFiles.Same(result[at].Before, item.Before) || !HistoryFiles.Same(result[at].After, item.After))
            {
                if (result[at].Writes || !HistoryFiles.Same(result[at].Before, item.Before))
                {
                    throw new HistoryException("History files conflict with another prepared change.");
                }
                result[at] = item;
            }
        }
    }

    /// <summary>One note's part of <see cref="IncludingAutomaticHistory"/>
    /// without external observations: the files to add to the journal,
    /// nothing written. <paramref name="acceptWritten"/> also accepts the
    /// note on disk already holding <paramref name="after"/>.</summary>
    internal static PreparedHistory Prepare(string root, string notePath, string before, string after, string source, string? label, string origin, bool acceptWritten, IReadOnlyList<FileChange> transaction)
    {
        var restore = source == RestoreSource;
        if (!Markdown(notePath) || notePath.StartsWith(".zerus/history/", StringComparison.Ordinal))
        {
            return PreparedHistory.Skip("Only Markdown notes have history.");
        }
        if (new AppleNote(notePath, after).StableId is not { } noteId || !HistoryText.Identity(noteId))
        {
            return PreparedHistory.Skip("The note has no supported zerus-id.");
        }
        if (HistoryText.SwiftEquals(HistoryText.Stripped(before), HistoryText.Stripped(after)))
        {
            return PreparedHistory.Skip("Only Zerus metadata changed.");
        }
        HistoryState state;
        try
        {
            state = HistoryFiles.State(root, notePath, noteId);
        }
        catch (Exception error) when (!restore && (HistoryFiles.Unreadable(error) || error is HistoryException))
        {
            return PreparedHistory.Skip(error.Message);
        }
        if (!state.Configuration.Enabled && !restore)
        {
            return PreparedHistory.Skip("Automatic history is off for this vault.");
        }
        if (!HistoryText.SwiftEquals(state.Note.Content, before) && !(acceptWritten && HistoryText.SwiftEquals(state.Note.Content, after)))
        {
            throw new HistoryException(notePath + " changed outside Zerus. Reload before saving history.");
        }
        var additions = new List<FileChange> { new(HistoryText.SettingsPath, state.Configuration.Bytes, state.Configuration.Bytes) };
        var blobs = new HashSet<string>(StringComparer.Ordinal);
        var fullRoot = Path.GetFullPath(root);
        FileChange? Pending(string path) => transaction.FirstOrDefault(change => string.Equals(change.Path, path, StringComparison.OrdinalIgnoreCase));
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
                Dictionary<string, object?> Uncaptured() => new(StringComparer.Ordinal) { ["path"] = link.Value, ["hash"] = null, ["extension"] = extension };
                // The image a link resolves to now, or one this change creates.
                string? location = null, relative = null;
                foreach (var candidate in VaultFiles.ResourceCandidates(link.Value, notePath, root))
                {
                    var path = Path.GetRelativePath(fullRoot, candidate).Replace('\\', '/');
                    if (File.Exists(candidate) || Pending(path) is { After: not null })
                    {
                        (location, relative) = (candidate, path);
                        break;
                    }
                }
                if (location is null || relative is null)
                {
                    result.Add(Uncaptured());
                    continue;
                }
                // If this change replaces the image, freeze each side's bytes.
                byte[] data;
                var pending = Pending(relative);
                if (pending is not null)
                {
                    if ((HistoryText.SwiftEquals(text, after) ? pending.After : pending.Before) is not { } bytes)
                    {
                        result.Add(Uncaptured());
                        continue;
                    }
                    data = bytes;
                }
                else
                {
                    data = File.ReadAllBytes(location);
                }
                var hash = HistoryText.Hash(data);
                var blob = HistoryText.BlobsFolder + hash;
                var existing = HistoryFiles.Read(root, blob);
                if (existing is not null && HistoryText.Hash(existing) != hash)
                {
                    throw new HistoryException("A history image blob is corrupt. Its data is preserved.");
                }
                if (blobs.Add(blob)) additions.Add(new FileChange(blob, existing, data));
                if (pending is null && !additions.Any(item => string.Equals(item.Path, relative, StringComparison.OrdinalIgnoreCase)))
                {
                    var current = File.ReadAllBytes(location);
                    additions.Add(new FileChange(relative, current, current));
                }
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
            additions.Add(new FileChange(path, null, bytes));
            return new HistoryRecord
            {
                Path = path, Bytes = bytes, Object = value, Id = id, ParentId = parentId, Timestamp = time, Source = source,
                Label = entryLabel, Checkpoint = checkpoint, Depth = depth, Hash = HistoryText.Hash(text), Content = text,
            };
        }
        var created = parent is null;
        try
        {
            parent ??= Entry(before, Guid.NewGuid().ToString("D"), null, 0, HistoryText.Timestamp(now), baseline: true);
            var parentDate = HistoryText.ParseDate(parent.Timestamp) ?? now;
            var nextTime = parentDate.AddMilliseconds(1) > now ? parentDate.AddMilliseconds(1) : now;
            var next = Entry(after, Guid.NewGuid().ToString("D"), parent.Id, parent.Depth + 1, HistoryText.Timestamp(nextTime), baseline: false);
            // The same checkpoint-family retention contract. Unknown or
            // incomplete records suppress pruning rather than risking loss.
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
            additions.AddRange(removedRecords.Select(record => new FileChange(record.Path, record.Bytes, null)));
            // Exact dependencies retain foreign edits and changed ancestry.
            var deleted = removedRecords.Select(record => record.Path).ToHashSet(StringComparer.Ordinal);
            additions.AddRange(state.Records.Where(pair => !deleted.Contains(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new FileChange(pair.Key, pair.Value, pair.Value)));
            var added = additions.Count(item => item.Before is null && item.After is not null && item.Path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal));
            return new PreparedHistory(additions, added, removedRecords.Count, null);
        }
        catch (Exception error) when (!restore && error is HistoryException)
        {
            throw new HistoryUnsupportedException(error.Message);
        }
    }

    internal static AppleJsonNumber Number(int value) => new(value.ToString(CultureInfo.InvariantCulture));
}

/// <summary>One note's history for a journaled change: the files to add
/// (<see cref="NoteHistory.Prepare"/>), or why nothing is recorded.</summary>
internal sealed record PreparedHistory(List<FileChange> Changes, int Added, int Removed, string? Skipped)
{
    public static PreparedHistory Skip(string reason) => new([], 0, 0, reason);
}

/// <summary>A save whose history could not be written; the save itself
/// goes ahead.</summary>
internal sealed class HistoryUnsupportedException(string message) : Exception(message);
