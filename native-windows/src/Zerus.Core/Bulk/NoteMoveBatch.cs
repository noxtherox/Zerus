using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zerus.Core.Bulk;

/// <summary><c>MacNoteMove</c>.</summary>
public sealed record NoteMove(string Source, string Destination, string Title);

/// <summary><c>MacNoteMoveIssue</c>.</summary>
public sealed record NoteMoveIssue(string Path, string Reason);

/// <summary>A reviewed multi-note move (<c>MacNoteMoveReview</c>): the
/// destination of every accepted note (numbered when the name is taken) and
/// the notes that will be skipped. Nothing is written until
/// <see cref="NoteMoveBatch.Apply"/>.</summary>
public sealed class NoteMoveReview
{
    internal NoteMoveReview(string root, List<NoteMove> moves, List<NoteMoveIssue> skipped, List<string> warnings,
        Dictionary<string, byte[]> notes, Dictionary<string, byte[]?> sidecars, Dictionary<string, double> created)
    {
        Root = root;
        Moves = moves;
        Skipped = skipped;
        Warnings = warnings;
        Notes = notes;
        Sidecars = sidecars;
        Created = created;
    }

    public string Root { get; }
    public IReadOnlyList<NoteMove> Moves { get; }
    public IReadOnlyList<NoteMoveIssue> Skipped { get; }
    public IReadOnlyList<string> Warnings { get; }
    internal Dictionary<string, byte[]> Notes { get; }
    internal Dictionary<string, byte[]?> Sidecars { get; }
    internal Dictionary<string, double> Created { get; }
}

/// <summary><c>MacNoteMoveResult</c>.</summary>
public sealed record NoteMoveResult(
    IReadOnlyList<NoteMove> Moved,
    IReadOnlyList<NoteMoveIssue> Skipped,
    IReadOnlyList<NoteMoveIssue> Failed,
    IReadOnlyList<NoteMoveIssue> Warnings,
    NoteMoveRecord? UndoRecord);

/// <summary>
/// <c>MacNoteMoveRecord</c>, stored as <c>.zerus/mac-move-history/&lt;id&gt;.json</c>
/// (Swift <c>JSONEncoder</c>: declaration order, reference-date seconds,
/// base64 file bytes). It keeps every rewritten file's bytes before and
/// after, so Undo and Redo restore settings and link spelling exactly.
/// </summary>
public sealed class NoteMoveRecord
{
    public required string Id { get; init; }
    public required double Date { get; init; }
    public required List<NoteMove> Moves { get; init; }
    internal List<FileChange> Changes { get; init; } = [];
    public required Dictionary<string, string> NoteHashes { get; init; }
    public required Dictionary<string, double> Created { get; init; }
    public bool Undone { get; init; }

    public string Path => NoteMoveBatch.HistoryFolder + "/" + Id + ".json";

    /// <summary>Files the moves rewrote, created or removed.</summary>
    public IReadOnlyList<string> ChangedPaths => Changes.Where(change => change.Writes).Select(change => change.Path).ToList();

    public DateTimeOffset When => BulkHistory.ReferenceDate.AddSeconds(Date);

    internal NoteMoveRecord With(List<NoteMove>? moves = null, List<FileChange>? changes = null, Dictionary<string, string>? hashes = null, Dictionary<string, double>? created = null, bool? undone = null) => new()
    {
        Id = Id, Date = Date, Moves = moves ?? Moves, Changes = changes ?? Changes, NoteHashes = hashes ?? NoteHashes, Created = created ?? Created, Undone = undone ?? Undone,
    };

    /// <summary><c>noteHash</c>: SHA-256 of the text without leading BOMs.</summary>
    internal static string Hash(string content) => VaultTransaction.Sha256(NoteEdit.Utf8.GetBytes(content.TrimStart('﻿')));

    internal byte[] Encode()
    {
        var json = new StringBuilder("{\"id\":").Append(RecordJson.String(Id))
            .Append(",\"date\":").Append(RecordJson.Number(Date))
            .Append(",\"moves\":[");
        json.AppendJoin(',', Moves.Select(move => "{\"source\":" + RecordJson.String(move.Source) + ",\"destination\":" + RecordJson.String(move.Destination) + ",\"title\":" + RecordJson.String(move.Title) + "}"));
        json.Append("],\"changes\":[");
        json.AppendJoin(',', Changes.Select(change =>
            "{\"path\":" + RecordJson.String(change.Path)
            + (change.Before is null ? string.Empty : ",\"before\":\"" + Convert.ToBase64String(change.Before) + "\"")
            + (change.After is null ? string.Empty : ",\"after\":\"" + Convert.ToBase64String(change.After) + "\"") + "}"));
        json.Append("],\"noteHashes\":{");
        json.AppendJoin(',', NoteHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => RecordJson.String(pair.Key) + ":" + RecordJson.String(pair.Value)));
        json.Append("},\"created\":{");
        json.AppendJoin(',', Created.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => RecordJson.String(pair.Key) + ":" + RecordJson.Number(pair.Value)));
        json.Append("},\"undone\":").Append(Undone ? "true" : "false").Append('}');
        return NoteEdit.Utf8.GetBytes(json.ToString());
    }

    internal static NoteMoveRecord Decode(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            static byte[]? Data(JsonElement element, string name) =>
                element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? Convert.FromBase64String(value.GetString()!) : null;
            return new NoteMoveRecord
            {
                Id = root.GetProperty("id").GetString()!,
                Date = root.GetProperty("date").GetDouble(),
                Moves = root.GetProperty("moves").EnumerateArray().Select(move => new NoteMove(
                    move.GetProperty("source").GetString()!, move.GetProperty("destination").GetString()!, move.GetProperty("title").GetString()!)).ToList(),
                Changes = root.GetProperty("changes").EnumerateArray().Select(change => new FileChange(change.GetProperty("path").GetString()!, Data(change, "before"), Data(change, "after"))).ToList(),
                NoteHashes = root.GetProperty("noteHashes").EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetString()!, StringComparer.Ordinal),
                Created = root.GetProperty("created").EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetDouble(), StringComparer.Ordinal),
                Undone = root.GetProperty("undone").GetBoolean(),
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new NoteOperationException("The move record uses an unsupported format.");
        }
    }
}

/// <summary><c>MacNoteMoveHistoryListing</c>.</summary>
public sealed record NoteMoveHistoryListing(IReadOnlyList<NoteMoveRecord> Records, IReadOnlyList<string> Issues);

/// <summary>A reviewed Undo or Redo of a move record (<c>MacNoteMoveHistoryReview</c>).</summary>
public sealed class NoteMoveHistoryReview
{
    internal NoteMoveHistoryReview(string root, NoteMoveRecord record, bool undo, List<FileChange> changes)
    {
        Root = root;
        Record = record;
        Undo = undo;
        Changes = changes;
    }

    public string Root { get; }
    public NoteMoveRecord Record { get; }
    public bool Undo { get; }
    public string Action => Undo ? "Undo" : "Redo";
    internal List<FileChange> Changes { get; }

    /// <summary>Files the review writes, and those it removes.</summary>
    public IReadOnlyList<string> ChangedPaths => Changes.Where(change => change.Writes && change.After is not null).Select(change => change.Path).ToList();

    public IReadOnlyList<string> RemovedPaths => Changes.Where(change => change.Writes && change.After is null).Select(change => change.Path).ToList();

    /// <summary>Notes the review rewrites, with their text before and after.</summary>
    public IReadOnlyList<(string Path, string Before, string After)> NoteChanges => Texts(Changes.Where(change => change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && change.Writes));

    /// <summary>Shared settings the review rewrites.</summary>
    public IReadOnlyList<(string Path, string Before, string After)> SettingChanges =>
        Texts(Changes.Where(change => change.Path is ".zerus/properties.json" or ".zerus/links.json" && change.Writes));

    private static List<(string, string, string)> Texts(IEnumerable<FileChange> changes) =>
        changes.Select(change => (change.Path, change.Before is null ? string.Empty : NoteEdit.Utf8.GetString(change.Before), change.After is null ? string.Empty : NoteEdit.Utf8.GetString(change.After))).ToList();
}

/// <summary>
/// Reviewed multi-note moves with Organization history (macOS
/// <c>MacNoteMoves.swift</c>, <c>MacNoteMoveHistory.swift</c>). Each note
/// moves through <see cref="NoteMoves.PrepareMove"/> (links, relations and
/// saved-link index kept) in its own Apple-format transaction that also
/// rewrites the batch's receipt in <c>.zerus/mac-move-history/</c>, so a
/// partial batch can still be undone. Undo/Redo refuse to replace later work.
/// </summary>
public static class NoteMoveBatch
{
    public const string HistoryFolder = ".zerus/mac-move-history";
    private static readonly string[] SettingFiles = [".zerus/properties.json", ".zerus/links.json"];

    private static List<AppleNote> Notes(string root, out List<ScannedNote> scanned)
    {
        scanned = Vault.Scan(root, (_, _) => { });
        return NoteMoves.Snapshot(root, scanned);
    }

    private static byte[]? Read(string root, string path) => VaultTransaction.Existing(VaultTransaction.Full(root, path));

    private static byte[] Bytes(string text) => NoteEdit.Utf8.GetBytes(text);

    private static byte[]? Bytes(string? text, bool _) => text is null ? null : NoteEdit.Utf8.GetBytes(text);

    private static bool Markdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>folding(options: [.caseInsensitive, .diacriticInsensitive])</c>.</summary>
    private static string Folded(string path)
    {
        var builder = new StringBuilder();
        foreach (var c in path.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        }
        return builder.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant().ToLowerInvariant();
    }

    private static double Created(string root, string path)
    {
        try
        {
            return (new DateTimeOffset(File.GetCreationTimeUtc(VaultTransaction.Full(root, path)), TimeSpan.Zero) - BulkHistory.ReferenceDate).TotalSeconds;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            return (DateTimeOffset.UtcNow - BulkHistory.ReferenceDate).TotalSeconds;
        }
    }

    /// <summary><c>retainMacMoveCreationDate</c>: keeps a rewritten note's
    /// original creation date when its bytes are still the expected ones.</summary>
    private static string? Retain(string root, string path, byte[] expected, double created)
    {
        try
        {
            var full = VaultTransaction.Full(root, path);
            if (!VaultTransaction.Same(Read(root, path), expected))
            {
                throw new NoteOperationException("The moved file changed before its original creation date could be restored.");
            }
            File.SetCreationTimeUtc(full, BulkHistory.ReferenceDate.AddSeconds(created).UtcDateTime);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or ArgumentException)
        {
            return "The note moved, but its creation date could not be retained: " + error.Message;
        }
    }

    /// <summary><c>prepareMacNoteMoves</c>. <paramref name="hasDraft"/> tells
    /// whether a note has a retained recovery draft on this device.</summary>
    public static NoteMoveReview Prepare(string root, IEnumerable<string> paths, string folder, Func<string, bool>? hasDraft = null)
    {
        folder = folder.Length == 0 ? string.Empty : FolderOperations.CleanForWindows(folder);
        if (folder.Length > 0)
        {
            FolderOperations.Location(root, folder);
        }
        var snapshot = Notes(root, out var scanned);
        var moves = new List<NoteMove>();
        var skipped = new List<NoteMoveIssue>();
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        var sidecars = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var path in SettingFiles)
        {
            sidecars[path] = Read(root, path);
        }
        var reserved = snapshot.Select(note => Folded(note.Path)).ToHashSet(StringComparer.Ordinal);
        foreach (var path in paths.Distinct(StringComparer.Ordinal).Order(RecordJson.Swift))
        {
            if (snapshot.FirstOrDefault(note => note.Path == path) is not { Trashed: false } note)
            {
                skipped.Add(new NoteMoveIssue(path, "The note is missing or in Trash."));
                continue;
            }
            if (hasDraft?.Invoke(path) == true)
            {
                skipped.Add(new NoteMoveIssue(path, "Resolve or export this note’s retained recovery draft before moving it."));
                continue;
            }
            var name = path[(path.LastIndexOf('/') + 1)..];
            var target = folder.Length == 0 ? name : folder + "/" + name;
            if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(new NoteMoveIssue(path, "Already in this folder."));
                continue;
            }
            var stem = AppleText.DeletingPathExtension(name);
            var extension = AppleText.PathExtension(name);
            string destination;
            for (var suffix = 1; ; suffix++)
            {
                var ending = (suffix == 1 ? string.Empty : " " + suffix.ToString(CultureInfo.InvariantCulture)) + (extension.Length == 0 ? string.Empty : "." + extension);
                var bounded = string.Empty;
                var elements = StringInfo.GetTextElementEnumerator(stem);
                while (elements.MoveNext())
                {
                    var next = bounded + elements.GetTextElement();
                    if (NoteEdit.Utf8.GetByteCount((next + ending).Normalize(NormalizationForm.FormD)) > 240) break;
                    bounded = next;
                }
                var candidate = (folder.Length == 0 ? string.Empty : folder + "/") + (bounded.Length == 0 ? "Note" : bounded) + ending;
                if (!reserved.Contains(Folded(candidate)) && !VaultTransaction.Exists(VaultTransaction.Full(root, candidate)))
                {
                    destination = candidate;
                    break;
                }
            }
            try
            {
                var plan = NoteMoves.PrepareMove(root, scanned, path, destination);
                foreach (var change in plan.Changes.Where(change => !Markdown(change.Path)))
                {
                    sidecars[change.Path] = Bytes(change.Before, true);
                }
                moves.Add(new NoteMove(path, destination, note.Title));
                reserved.Add(Folded(destination));
            }
            catch (Exception error) when (error is NoteOperationException or VaultException or IOException or UnauthorizedAccessException)
            {
                skipped.Add(new NoteMoveIssue(path, error.Message));
            }
        }
        return new NoteMoveReview(
            root, moves, skipped, warnings.ToList(),
            snapshot.ToDictionary(note => note.Path, note => Bytes(note.Content), StringComparer.Ordinal),
            sidecars,
            snapshot.ToDictionary(note => note.Path, note => Created(root, note.Path), StringComparer.Ordinal));
    }

    /// <summary>
    /// <c>applyMacNoteMoves</c>: each accepted move is one transaction; when
    /// a note or shared setting changed after the review, that move and the
    /// rest are reported as not moved while earlier moves stay saved.
    /// </summary>
    public static NoteMoveResult Apply(NoteMoveReview review, Func<string, bool>? hasDraft = null, Action<int, int>? progress = null) =>
        Apply(review, hasDraft, progress, DateTimeOffset.UtcNow, Guid.NewGuid());

    internal static NoteMoveResult Apply(NoteMoveReview review, Func<string, bool>? hasDraft, Action<int, int>? progress, DateTimeOffset now, Guid id)
    {
        var root = review.Root;
        var expected = new Dictionary<string, byte[]>(review.Notes, StringComparer.Ordinal);
        var sidecars = new Dictionary<string, byte[]?>(review.Sidecars, StringComparer.Ordinal);
        var moved = new List<NoteMove>();
        var failed = new List<NoteMoveIssue>();
        var warnings = new List<NoteMoveIssue>();
        var record = new NoteMoveRecord
        {
            Id = id.ToString("D").ToLowerInvariant(),
            Date = (now - BulkHistory.ReferenceDate).Ticks / (double)TimeSpan.TicksPerSecond,
            Moves = [],
            Changes = [],
            NoteHashes = new(StringComparer.Ordinal),
            Created = new(StringComparer.Ordinal),
        };
        byte[]? recordBytes = null;
        for (var index = 0; index < review.Moves.Count; index++)
        {
            var move = review.Moves[index];
            try
            {
                if (hasDraft?.Invoke(move.Source) == true)
                {
                    throw new NoteOperationException("A recovery draft appeared for this note. Resolve it before moving.");
                }
                var current = Notes(root, out var scanned);
                if (current.Count != expected.Count || !current.All(note => expected.TryGetValue(note.Path, out var bytes) && VaultTransaction.Same(bytes, Bytes(note.Content))))
                {
                    throw new NoteOperationException("Notes changed after review. Review the remaining moves again.");
                }
                foreach (var (path, bytes) in sidecars)
                {
                    if (!VaultTransaction.Same(Read(root, path), bytes))
                    {
                        throw new NoteOperationException("Shared settings or link records changed. Review the remaining moves again.");
                    }
                }
                var plan = NoteMoves.PrepareMove(root, scanned, move.Source, move.Destination);
                var changes = plan.Changes.Select(change => new FileChange(change.Path, Bytes(change.Before, true), Bytes(change.After, true))).ToList();
                var composed = record.Changes.ToDictionary(change => change.Path, StringComparer.Ordinal);
                foreach (var change in changes)
                {
                    composed[change.Path] = composed.TryGetValue(change.Path, out var previous) ? new FileChange(change.Path, previous.Before, change.After) : change;
                }
                var hashes = expected.ToDictionary(pair => pair.Key, pair => NoteMoveRecord.Hash(NoteEdit.Utf8.GetString(pair.Value)), StringComparer.Ordinal);
                foreach (var change in changes.Where(change => Markdown(change.Path)))
                {
                    if (change.After is null) hashes.Remove(change.Path);
                    else hashes[change.Path] = NoteMoveRecord.Hash(NoteEdit.Utf8.GetString(change.After));
                }
                var created = new Dictionary<string, double>(record.Created, StringComparer.Ordinal);
                foreach (var (path, date) in review.Created)
                {
                    created.TryAdd(path, date);
                }
                var next = record.With(
                    moves: [.. record.Moves, move],
                    changes: composed.Values.Where(change => change.Writes || !Markdown(change.Path)).OrderBy(change => change.Path, RecordJson.Swift).ToList(),
                    hashes: hashes,
                    created: created);
                var nextBytes = next.Encode();
                VaultTransaction.ApplyRecordingHistory(root, [.. changes, new FileChange(next.Path, recordBytes, nextBytes)]);
                foreach (var change in changes.Where(change => Markdown(change.Path) && change.After is not null && change.Writes))
                {
                    var original = change.Path == move.Destination ? move.Source : change.Path;
                    if (review.Created.TryGetValue(original, out var date) && Retain(root, change.Path, change.After!, date) is { } warning)
                    {
                        warnings.Add(new NoteMoveIssue(change.Path, warning));
                    }
                }
                foreach (var change in changes)
                {
                    if (Markdown(change.Path))
                    {
                        if (change.After is null) expected.Remove(change.Path);
                        else expected[change.Path] = change.After;
                    }
                    else
                    {
                        sidecars[change.Path] = change.After;
                    }
                }
                record = next;
                recordBytes = nextBytes;
                moved.Add(move);
                progress?.Invoke(index + 1, review.Moves.Count);
            }
            catch (Exception error) when (error is NoteOperationException or VaultException or IOException or UnauthorizedAccessException)
            {
                failed.AddRange(review.Moves.Skip(index).Select(item => new NoteMoveIssue(item.Source, item.Source == move.Source ? error.Message : "Not attempted after a move was blocked. Review this note again.")));
                break;
            }
        }
        return new NoteMoveResult(moved, review.Skipped, failed, warnings, moved.Count == 0 ? null : record);
    }

    /// <summary><c>macNoteMoveHistory</c>: every readable receipt, newest
    /// first; unreadable ones are listed as issues and left untouched.</summary>
    public static NoteMoveHistoryListing History(string root)
    {
        var folder = VaultTransaction.Full(root, HistoryFolder);
        var records = new List<NoteMoveRecord>();
        var issues = new List<string>();
        if (!Directory.Exists(folder))
        {
            return new NoteMoveHistoryListing(records, issues);
        }
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal))
        {
            try
            {
                var record = NoteMoveRecord.Decode(File.ReadAllBytes(Path.Combine(folder, file!)));
                if (!Guid.TryParseExact(record.Id, "D", out _) || file != record.Id + ".json")
                {
                    throw new NoteOperationException("The move history identity is invalid.");
                }
                records.Add(record);
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issues.Add(file + ": " + error.Message + " Original file preserved.");
            }
        }
        return new NoteMoveHistoryListing(records.OrderByDescending(record => record.Date).ToList(), issues);
    }

    /// <summary><c>prepareMacNoteMoveHistory</c>.</summary>
    public static NoteMoveHistoryReview PrepareHistory(string root, string id, bool undo, Func<string, bool>? hasDraft = null)
    {
        if (!Guid.TryParseExact(id, "D", out _))
        {
            throw new NoteOperationException("This move record is unavailable.");
        }
        var action = undo ? "Undo" : "Redo";
        var path = HistoryFolder + "/" + id + ".json";
        var bytes = Read(root, path) ?? throw new NoteOperationException("This move record is unavailable.");
        var record = NoteMoveRecord.Decode(bytes);
        if (record.Id != id || record.Undone == undo || record.Moves.Count == 0)
        {
            throw new NoteOperationException("These moves are no longer available for " + action + ". Refresh history.");
        }
        if (record.Changes.Select(change => change.Path).Distinct(StringComparer.Ordinal).Count() != record.Changes.Count
            || record.Moves.Select(move => move.Source).Distinct(StringComparer.Ordinal).Count() != record.Moves.Count
            || record.Moves.Select(move => move.Destination).Distinct(StringComparer.Ordinal).Count() != record.Moves.Count
            || record.Moves.Any(move => move.Source == move.Destination)
            || !record.Changes.All(change => (Markdown(change.Path) || SettingFiles.Contains(change.Path))
                && !change.Path.StartsWith(HistoryFolder + "/", StringComparison.OrdinalIgnoreCase) && !change.Path.StartsWith(VaultTransaction.JournalFolder + "/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new NoteOperationException("This move receipt is invalid. No files were changed.");
        }
        var raw = Notes(root, out var scanned);
        var hashes = raw.ToDictionary(note => note.Path, note => NoteMoveRecord.Hash(note.Content), StringComparer.Ordinal);
        var expected = new Dictionary<string, string>(record.NoteHashes, StringComparer.Ordinal);
        if (!undo)
        {
            // Receipts store the forward result. Reconstruct the exact pre-move
            // note set from their original bytes, including deleted destinations.
            foreach (var change in record.Changes.Where(change => Markdown(change.Path)))
            {
                if (change.Before is null) expected.Remove(change.Path);
                else expected[change.Path] = NoteMoveRecord.Hash(NoteEdit.Utf8.GetString(change.Before));
            }
        }
        if (hashes.Count != expected.Count || hashes.Any(pair => expected.GetValueOrDefault(pair.Key) != pair.Value))
        {
            var affected = record.Changes.Where(change => change.Writes).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            // Later work in notes that the receipt rewrites must stay protected.
            if (!affected.Where(Markdown).All(item => hashes.GetValueOrDefault(item) == expected.GetValueOrDefault(item)))
            {
                throw new NoteOperationException("Notes changed after these moves. " + action + " cannot replace later work. Move the notes using a fresh move review instead.");
            }
            string? Identity(string changePath, byte[]? content) => content is null ? null : new AppleNote(changePath, NoteEdit.Utf8.GetString(content)).StableId;
            var displaced = record.Changes.Where(change => Markdown(change.Path)).Select(change => Identity(change.Path, undo ? change.After : change.Before)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var restored = record.Changes.Where(change => Markdown(change.Path)).Select(change => Identity(change.Path, undo ? change.Before : change.After)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var identity in displaced.Except(restored))
            {
                if (raw.Any(note => !affected.Contains(note.Path) && note.Content.Contains(identity, StringComparison.Ordinal)))
                {
                    throw new NoteOperationException("Note references changed after these moves. " + action + " cannot remove an identity used by newer work. Use a fresh move review.");
                }
            }
            // Unrelated edits and new notes may remain. Replan each direction
            // against the current graph: a new incoming link or relation must
            // not require a write outside this receipt's reviewed changes.
            foreach (var move in record.Moves)
            {
                var plan = NoteMoves.PrepareMove(root, scanned, undo ? move.Destination : move.Source, undo ? move.Source : move.Destination);
                if (!plan.Changes.Where(change => change.Before != change.After).All(change => affected.Contains(change.Path)))
                {
                    throw new NoteOperationException("Note references changed after these moves. " + action + " needs a fresh move review to preserve the newer links.");
                }
            }
        }
        var changes = undo ? record.Changes.Select(change => new FileChange(change.Path, change.After, change.Before)).ToList() : record.Changes.ToList();
        // Freeze every note through review, including those with no link changes.
        var guarded = changes.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var note in raw.Where(note => !guarded.Contains(note.Path)))
        {
            var current = Read(root, note.Path);
            changes.Add(new FileChange(note.Path, current, current));
        }
        if (changes.FirstOrDefault(change => Markdown(change.Path) && change.Writes && hasDraft?.Invoke(change.Path) == true) is { } drafted)
        {
            throw new NoteOperationException($"A retained draft exists for {drafted.Path}. Save or resolve it before changing these moves.");
        }
        changes.Add(new FileChange(path, bytes, record.With(undone: undo).Encode()));
        // Detect an occupied target or changed shared setting before presenting the review.
        foreach (var change in changes)
        {
            if (!VaultTransaction.Same(Read(root, change.Path), change.Before))
            {
                throw new NoteOperationException(change.Path + " changed after these moves. " + action + " preserves the newer file; use a fresh move review.");
            }
        }
        return new NoteMoveHistoryReview(root, record, undo, changes);
    }

    /// <summary><c>applyMacNoteMoveHistory</c>.</summary>
    public static void ApplyHistory(NoteMoveHistoryReview review, Func<string, bool>? hasDraft = null)
    {
        var paths = review.Changes.Where(change => Markdown(change.Path) && change.Writes).Select(change => change.Path).ToList();
        VaultTransaction.ApplyRecordingHistory(review.Root, review.Changes, () =>
        {
            if (paths.FirstOrDefault(item => hasDraft?.Invoke(item) == true) is { } drafted)
            {
                throw new NoteOperationException($"A retained draft exists for {drafted}. Save or resolve it before changing these moves.");
            }
        });
        foreach (var change in review.Changes.Where(change => Markdown(change.Path) && change.Writes && change.After is not null))
        {
            var original = review.Undo ? change.Path : review.Record.Moves.FirstOrDefault(move => move.Destination == change.Path)?.Source ?? change.Path;
            if (review.Record.Created.TryGetValue(original, out var date))
            {
                Retain(review.Root, change.Path, change.After!, date);
            }
        }
    }

    /// <summary>The path a note has after the review is applied.</summary>
    public static IReadOnlyDictionary<string, string> Mapping(NoteMoveHistoryReview review) =>
        review.Record.Moves.ToDictionary(move => review.Undo ? move.Destination : move.Source, move => review.Undo ? move.Source : move.Destination, StringComparer.Ordinal);
}
