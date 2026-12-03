using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Zerus.Core;

/// <summary>One file of a <see cref="VaultTransaction"/>, as exact bytes.
/// <see cref="Before"/> null means the file must not exist; <see cref="After"/>
/// null deletes it. Equal bytes make the entry a read-only check.</summary>
internal sealed record FileChange(string Path, byte[]? Before, byte[]? After)
{
    public bool Writes => !VaultTransaction.Same(Before, After);
}

/// <summary>
/// Port of <c>VaultFiles.applyTransaction</c> and its recovery
/// (native-ios/Sources/VaultTransaction.swift) for the operations this port
/// performs. The write-ahead record in <c>.zerus/native-transactions/&lt;uuid&gt;.json</c>
/// is the Apple <c>VaultTransactionRecord</c> (<c>version</c>,
/// <c>committed</c>, <c>changes</c> with base64 <c>before</c>/<c>after</c>),
/// so a Mac or iPhone that opens the vault after Windows stopped part-way
/// restores the original files exactly as it would its own interrupted
/// change, and Windows recovers Apple records the same way.
/// <para>
/// Differences: there is no <c>NSFileCoordinator</c> on Windows (every file
/// is compared with its expected bytes immediately before it is written
/// instead), and the saved-link index is not added (callers refuse changes
/// that would need it). Automatic note history is recorded by
/// <see cref="ApplyRecordingHistory"/> right after the change commits rather
/// than inside the same record (history is best-effort metadata). An
/// interrupted change that conflicts with an outside edit raises
/// <see cref="VaultRecoveryRequiredException"/> for the recovery review
/// (<see cref="VaultRecovery"/>).
/// </para>
/// </summary>
internal static class VaultTransaction
{
    public const string JournalFolder = ".zerus/native-transactions";
    internal const string RecoveryFolder = ".zerus/native-recovery";

    public static bool Same(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    public static void Apply(string root, IReadOnlyList<FileChange> changes, Action? validate = null) =>
        Apply(root, changes, validate, Guid.NewGuid());

    /// <summary><see cref="Apply(string, IReadOnlyList{FileChange}, Action?)"/>
    /// followed by <c>includingAutomaticHistory</c>: every rewritten Markdown
    /// note (it existed before and after, outside <c>.zerus/history</c>) whose
    /// text changed in more than its <c>zerus-*</c> keys gets an automatic
    /// history version, exactly as a save of that note would
    /// (<see cref="History.NoteHistory.RecordSave"/>). Created and removed
    /// files get none, as on the Apple apps.</summary>
    public static void ApplyRecordingHistory(string root, IReadOnlyList<FileChange> changes, Action? validate = null, string source = History.NoteHistory.DesktopSource)
    {
        Apply(root, changes, validate);
        RecordHistory(root, changes, source);
    }

    /// <summary>The history half of <see cref="ApplyRecordingHistory"/>, for
    /// changes that were just committed. Never throws for history problems:
    /// the change itself already succeeded.</summary>
    internal static void RecordHistory(string root, IEnumerable<FileChange> changes, string source = History.NoteHistory.DesktopSource)
    {
        foreach (var change in changes)
        {
            if (!change.Writes || change.Before is null || change.After is null
                || !change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || change.Path.StartsWith(".zerus/history/", StringComparison.Ordinal)
                || History.HistoryFiles.Decode(change.Before) is not { } before || History.HistoryFiles.Decode(change.After) is not { } after)
            {
                continue;
            }
            try
            {
                History.NoteHistory.RecordSave(root, change.Path, before, after, source);
            }
            catch (History.HistoryException)
            {
                // The note changed again right after this change; its own save records it.
            }
        }
    }

    internal static void Apply(string root, IReadOnlyList<FileChange> changes, Action? validate, Guid journalId)
    {
        if (changes.Count == 0)
        {
            return;
        }
        if (changes.Select(change => change.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != changes.Count)
        {
            throw new NoteOperationException("A file appears more than once in this change.");
        }
        FolderOperations.Recover(root);
        var journalPath = JournalFolder + "/" + journalId.ToString("D") + ".json";
        var journal = Full(root, journalPath);
        var targets = changes.Select(change =>
        {
            if (Inside(change.Path, JournalFolder))
            {
                throw new NoteOperationException("A change cannot overwrite its recovery records.");
            }
            return Full(root, change.Path);
        }).ToList();
        for (var index = 0; index < changes.Count; index++)
        {
            if (!Same(Existing(targets[index]), changes[index].Before))
            {
                throw new NoteOperationException($"{changes[index].Path} changed outside Zerus. No files were changed; reload and try again.");
            }
        }
        validate?.Invoke();
        var written = changes.Where(change => change.Writes).ToList();
        if (written.Count == 0)
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        WriteAtomic(journal, Record(committed: false, written));
        var attempted = new List<int>();
        try
        {
            for (var index = 0; index < changes.Count; index++)
            {
                var change = changes[index];
                if (!Same(Existing(targets[index]), change.Before))
                {
                    throw new NoteOperationException($"{change.Path} changed while this operation was preparing. The change was canceled.");
                }
                if (change.Writes)
                {
                    attempted.Add(index);
                    Replace(targets[index], change.After);
                }
            }
            WriteAtomic(journal, Record(committed: true, written));
        }
        catch (Exception)
        {
            var rollbackFailed = false;
            foreach (var index in Enumerable.Reverse(attempted))
            {
                var change = changes[index];
                try
                {
                    var current = Existing(targets[index]);
                    if (Same(current, change.After))
                    {
                        Replace(targets[index], change.Before);
                    }
                    else if (!Same(current, change.Before))
                    {
                        rollbackFailed = true;
                    }
                }
                catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                {
                    rollbackFailed = true;
                }
            }
            if (rollbackFailed)
            {
                throw new NoteOperationException($"This change could not finish. Its recovery record is kept at {journalPath}. Reopen the vault to recover the original files.");
            }
            TryDelete(journal);
            throw;
        }
        TryDelete(journal);
    }

    /// <summary><c>recoverPendingTransactions</c>: an uncommitted record
    /// restores every original (version 1) or finishes a confirmed recovery
    /// (version 2); a committed record is only removed.</summary>
    public static int RecoverPending(string root)
    {
        var folder = Full(root, JournalFolder);
        if (!Directory.Exists(folder))
        {
            return 0;
        }
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(folder).Where(file => Path.GetExtension(file) == ".json").Order(StringComparer.Ordinal))
        {
            var relative = JournalFolder + "/" + Path.GetFileName(file);
            var original = File.ReadAllBytes(file);
            var (committed, finish, records) = ParseRecord(root, original, relative);
            if (!committed)
            {
                var targets = records.Select(change => Full(root, change.Path)).ToList();
                var current = targets.Select(Existing).ToList();
                // Conflicting outside changes and the original record are
                // retained for the recovery review (VaultRecoveryRequired).
                var files = records.Select((change, index) => new VaultRecoveryFile(change.Path, change.Before, change.After, current[index])).ToList();
                if (!files.All(file => Same(file.Current, file.Original) || Same(file.Current, file.Intended)))
                {
                    throw new VaultRecoveryRequiredException(new VaultRecoveryReview(relative, original, files));
                }
                if (!Same(File.ReadAllBytes(file), original))
                {
                    throw new NoteOperationException("A recovery record changed outside Zerus. Reopen the vault to retry.");
                }
                for (var index = 0; index < records.Count; index++)
                {
                    var desired = finish ? records[index].After : records[index].Before;
                    if (!Same(current[index], desired))
                    {
                        Replace(targets[index], desired);
                    }
                }
            }
            File.Delete(file);
            count++;
        }
        return count;
    }

    internal static (bool Committed, bool Finish, List<FileChange> Changes) ParseRecord(string root, byte[] bytes, string path)
    {
        var unsupported = new NoteOperationException($"An unsupported recovery record was preserved at {path}.");
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var value = document.RootElement;
            var version = value.GetProperty("version").GetInt32();
            var committed = value.GetProperty("committed").GetBoolean();
            bool? finish = value.TryGetProperty("finishRecovery", out var flag) && flag.ValueKind != JsonValueKind.Null ? flag.GetBoolean() : null;
            var changes = value.GetProperty("changes").EnumerateArray().Select(change => new FileChange(
                change.GetProperty("path").GetString()!,
                OptionalData(change, "before"),
                OptionalData(change, "after"))).ToList();
            if (!((version == 1 && finish is null) || (version == 2 && finish == true)) || changes.Count == 0
                || changes.Select(change => change.Path).Distinct(StringComparer.Ordinal).Count() != changes.Count
                || changes.Any(change => Inside(change.Path, JournalFolder) || Inside(change.Path, RecoveryFolder)))
            {
                throw unsupported;
            }
            foreach (var change in changes)
            {
                Full(root, change.Path);
            }
            return (committed, finish == true, changes);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or NoteOperationException)
        {
            throw unsupported;
        }
    }

    private static byte[]? OptionalData(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? Convert.FromBase64String(value.GetString()!) : null;

    /// <summary>Swift <c>JSONEncoder().encode(VaultTransactionRecord)</c>:
    /// declaration order, base64 data, absent optionals omitted.</summary>
    internal static byte[] Record(bool committed, IEnumerable<FileChange> changes, bool finishRecovery = false)
    {
        var json = new StringBuilder("{\"version\":").Append(finishRecovery ? '2' : '1').Append(",\"committed\":").Append(committed ? "true" : "false").Append(",\"changes\":[");
        var first = true;
        foreach (var change in changes)
        {
            json.Append(first ? "{" : ",{");
            first = false;
            json.Append("\"path\":").Append(RecordJson.String(change.Path));
            if (change.Before is not null) json.Append(",\"before\":\"").Append(Convert.ToBase64String(change.Before)).Append('"');
            if (change.After is not null) json.Append(",\"after\":\"").Append(Convert.ToBase64String(change.After)).Append('"');
            json.Append('}');
        }
        json.Append(']');
        if (finishRecovery) json.Append(",\"finishRecovery\":true");
        return Encoding.UTF8.GetBytes(json.Append('}').ToString());
    }

    // ---- File helpers ----

    public static bool Inside(string path, string folder) =>
        path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    /// <summary>A vault-relative path as an absolute path, refusing anything
    /// that could leave the vault.</summary>
    public static string Full(string root, string relative)
    {
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Contains('\\', StringComparison.Ordinal) || relative.Contains('\0', StringComparison.Ordinal)
            || relative.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new NoteOperationException("This path is outside the vault.");
        }
        return Path.Combine(Path.GetFullPath(root), relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public static bool Exists(string full) => File.Exists(full) || Directory.Exists(full);

    public static byte[]? Existing(string full) => File.Exists(full) ? File.ReadAllBytes(full) : Directory.Exists(full) ? throw new NoteOperationException("A folder is in the way of a file this change writes.") : null;

    public static void Replace(string full, byte[]? data)
    {
        if (data is null)
        {
            if (File.Exists(full))
            {
                File.Delete(full);
            }
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        WriteAtomic(full, data);
    }

    /// <summary>Writes through a flushed temporary sibling and an atomic
    /// replace. Replacing a file keeps its creation date
    /// (<c>MacAtomicFileWrite</c>), without relying on NTFS tunnelling.</summary>
    public static void WriteAtomic(string full, byte[] data)
    {
        var created = CreationTime(full);
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, $".zerus-write-{Environment.ProcessId}-{Guid.CreateVersion7():D}");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, full, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        RestoreCreationTime(full, created);
    }

    /// <summary>The creation date of an existing file, or null.</summary>
    internal static DateTime? CreationTime(string full)
    {
        try
        {
            return File.Exists(full) ? File.GetCreationTimeUtc(full) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Gives a replaced file back its original creation date
    /// (best-effort: the new contents are already saved).</summary>
    internal static void RestoreCreationTime(string full, DateTime? created)
    {
        if (created is not { } date)
        {
            return;
        }
        try
        {
            if (File.GetCreationTimeUtc(full) != date)
            {
                File.SetCreationTimeUtc(full, date);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    public static void TryDelete(string full)
    {
        try
        {
            File.Delete(full);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}

/// <summary>Swift <c>JSONEncoder</c> scalar spellings for the records this
/// port writes. Apple reads these records with <c>JSONDecoder</c> and only
/// compares them after decoding, so key order inside free-form maps (file
/// names) need not match Apple's byte for byte; everything else does.</summary>
internal static class RecordJson
{
    /// <summary>A JSON string with Foundation's default escaping: <c>/</c> as
    /// <c>\/</c>, short escapes for common control characters.</summary>
    public static string String(string value, bool escapeSlashes = true)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '/' when escapeSlashes => "\\/",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\b' => "\\b",
                '\f' => "\\f",
                < ' ' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }
        return builder.Append('"').ToString();
    }

    /// <summary>A <c>Double</c> in its shortest round-trip spelling.</summary>
    public static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Swift <c>String</c> ordering: NFC-normalized Unicode scalar values.</summary>
    public static int SwiftCompare(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null ? (right is null ? 0 : -1) : 1;
        }
        string a, b;
        try
        {
            a = left.Normalize(NormalizationForm.FormC);
            b = right.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return string.CompareOrdinal(left, right);
        }
        var x = a.EnumerateRunes().GetEnumerator();
        var y = b.EnumerateRunes().GetEnumerator();
        while (true)
        {
            var more = x.MoveNext();
            var other = y.MoveNext();
            if (!more || !other)
            {
                return more == other ? 0 : more ? 1 : -1;
            }
            if (x.Current != y.Current)
            {
                return x.Current.Value.CompareTo(y.Current.Value);
            }
        }
    }

    public static readonly IComparer<string> Swift = Comparer<string>.Create(SwiftCompare);
}
