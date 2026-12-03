using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zerus.Core;

/// <summary><c>VaultRecoveryChoice</c>: which saved version a file keeps.</summary>
public enum VaultRecoveryChoice
{
    Current,
    Original,
    Intended,
}

/// <summary>One file of an interrupted change (<c>VaultRecoveryFile</c>):
/// its bytes before the change, the change's result and what is on disk
/// now. Null means no file.</summary>
public sealed record VaultRecoveryFile(string Path, byte[]? Original, byte[]? Intended, byte[]? Current)
{
    public byte[]? DataFor(VaultRecoveryChoice choice) => choice switch
    {
        VaultRecoveryChoice.Original => Original,
        VaultRecoveryChoice.Intended => Intended,
        _ => Current,
    };

    /// <summary>The current file contains an outside change.</summary>
    public bool OutsideChange => !VaultTransaction.Same(Current, Original) && !VaultTransaction.Same(Current, Intended);
}

/// <summary><c>VaultRecoveryReview</c>: the interrupted record (exact bytes)
/// and every file it touches.</summary>
public sealed record VaultRecoveryReview(string JournalPath, byte[] JournalBytes, IReadOnlyList<VaultRecoveryFile> Files);

/// <summary><c>VaultRecoveryRequired</c>: recovery stopped because an outside
/// edit conflicts with an interrupted change. Nothing was changed; every
/// record is kept until <see cref="VaultRecovery.Resolve"/>.</summary>
public sealed class VaultRecoveryRequiredException(VaultRecoveryReview review)
    : NoteOperationException($"A pending change conflicts with an outside edit to {review.Files.FirstOrDefault(file => file.OutsideChange)?.Path ?? "a file"}. Review the saved versions before reopening this vault.")
{
    public VaultRecoveryReview Review { get; } = review;
}

/// <summary>A saved recovery copy (<c>VaultRecoveryCopy</c>).</summary>
public sealed record VaultRecoveryCopy(string Path, DateTime Modified, long Bytes);

/// <summary>An unsaved editor draft kept in a recovery copy
/// (<c>VaultRecoveryDraft</c>): the note's path and its full text.</summary>
public sealed record VaultRecoveryDraft(string Path, byte[] Data);

/// <summary>A decoded recovery copy (<c>VaultRecoveryArchive</c>).</summary>
public sealed record VaultRecoveryArchive(DateTimeOffset Created, string JournalPath, IReadOnlyList<VaultRecoveryFile> Files, IReadOnlyDictionary<string, VaultRecoveryChoice> Choices)
{
    /// <summary>Unsaved editor drafts seen during the review (none when absent).</summary>
    public IReadOnlyList<VaultRecoveryDraft> Drafts { get; init; } = [];
}

/// <summary>
/// The interrupted-change recovery review (native-ios VaultTransaction.swift
/// <c>resolveRecovery</c>, <c>recoveryCopies</c>; VaultRecoveryView.swift).
/// Applying choices first saves every reviewed version to
/// <c>.zerus/native-recovery/&lt;uuid&gt;.json</c>, then replaces the
/// interrupted record with a version 2 record (<c>finishRecovery</c>) so an
/// interruption resumes the confirmed choices, writes the chosen versions,
/// and removes the record.
/// </summary>
public static class VaultRecovery
{
    private static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The Apple choice label.</summary>
    public static string Label(VaultRecoveryChoice choice) => choice switch
    {
        VaultRecoveryChoice.Original => "Use original",
        VaultRecoveryChoice.Intended => "Use intended",
        _ => "Keep current",
    };

    private static string Raw(VaultRecoveryChoice choice) => choice switch
    {
        VaultRecoveryChoice.Original => "original",
        VaultRecoveryChoice.Intended => "intended",
        _ => "current",
    };

    /// <summary>How many files the choices change.</summary>
    public static int ChangedCount(VaultRecoveryReview review, IReadOnlyDictionary<string, VaultRecoveryChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(choices);
        return review.Files.Count(file => !VaultTransaction.Same(file.DataFor(choices.GetValueOrDefault(file.Path)), file.Current));
    }

    /// <summary>Applies the reviewed choices; returns the recovery copy's
    /// path. Unsaved editor <paramref name="drafts"/> are kept in the copy
    /// too; they never replace the choices.</summary>
    public static string Resolve(string root, VaultRecoveryReview review, IReadOnlyDictionary<string, VaultRecoveryChoice> choices, IReadOnlyList<VaultRecoveryDraft>? drafts = null) =>
        Resolve(root, review, choices, DateTimeOffset.UtcNow, Guid.NewGuid(), drafts);

    internal static string Resolve(string root, VaultRecoveryReview review, IReadOnlyDictionary<string, VaultRecoveryChoice> choices, DateTimeOffset now, Guid archiveId, IReadOnlyList<VaultRecoveryDraft>? drafts = null)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(choices);
        var (_, _, record) = VaultTransaction.ParseRecord(root, review.JournalBytes, review.JournalPath);
        if (!review.JournalPath.StartsWith(VaultTransaction.JournalFolder + "/", StringComparison.Ordinal) || !review.JournalPath.EndsWith(".json", StringComparison.Ordinal)
            || !review.Files.Select(file => file.Path).SequenceEqual(record.Select(change => change.Path), StringComparer.Ordinal)
            || !choices.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(review.Files.Select(file => file.Path)))
        {
            throw new NoteOperationException("Review every affected file before applying recovery.");
        }
        var changes = review.Files.Select(file => new FileChange(file.Path, file.Current, file.DataFor(choices[file.Path]))).ToList();
        var archivePath = VaultTransaction.RecoveryFolder + "/" + archiveId.ToString("D").ToLowerInvariant() + ".json";
        var archive = VaultTransaction.Full(root, archivePath);
        var journal = VaultTransaction.Full(root, review.JournalPath);
        var targets = changes.Select(change => VaultTransaction.Full(root, change.Path)).ToList();
        if (!VaultTransaction.Same(VaultTransaction.Existing(journal), review.JournalBytes))
        {
            throw new NoteOperationException("The pending change was updated. Refresh this review before applying your choices.");
        }
        for (var index = 0; index < changes.Count; index++)
        {
            if (!VaultTransaction.Same(VaultTransaction.Existing(targets[index]), changes[index].Before))
            {
                throw new NoteOperationException($"{changes[index].Path} changed since this review. Refresh it before applying your choices; no files were changed.");
            }
        }
        if (File.Exists(archive))
        {
            throw new NoteOperationException("The recovery copy already exists. Refresh this review and retry.");
        }
        // The copy retains every reviewed alternative, including binary files
        // and absent versions. Never replace the old journal first.
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        VaultTransaction.WriteAtomic(archive, Archive(review, choices, now, drafts));
        // On interruption, version 2 resumes these confirmed choices; an
        // outside edit instead opens another review without overwriting.
        VaultTransaction.WriteAtomic(journal, VaultTransaction.Record(committed: false, changes, finishRecovery: true));
        for (var index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            if (!change.Writes) continue;
            if (!VaultTransaction.Same(VaultTransaction.Existing(targets[index]), change.Before))
            {
                throw new NoteOperationException($"{change.Path} changed during recovery. Reopen the review to continue safely.");
            }
            VaultTransaction.Replace(targets[index], change.After);
        }
        VaultTransaction.WriteAtomic(journal, VaultTransaction.Record(committed: true, changes, finishRecovery: true));
        VaultTransaction.TryDelete(journal);
        return archivePath;
    }

    /// <summary>Swift <c>JSONEncoder().encode(VaultRecoveryArchive)</c>:
    /// declaration order, the date as seconds since 2001, base64 data,
    /// absent versions omitted, and <c>drafts</c> (path, data) only when
    /// there are any (<c>drafts.isEmpty ? nil : drafts</c>).</summary>
    internal static byte[] Archive(VaultRecoveryReview review, IReadOnlyDictionary<string, VaultRecoveryChoice> choices, DateTimeOffset created, IReadOnlyList<VaultRecoveryDraft>? drafts = null)
    {
        var json = new StringBuilder("{\"version\":1,\"created\":")
            .Append(RecordJson.Number((created - ReferenceDate).Ticks / (double)TimeSpan.TicksPerSecond))
            .Append(",\"journalPath\":").Append(RecordJson.String(review.JournalPath))
            .Append(",\"journalBytes\":\"").Append(Convert.ToBase64String(review.JournalBytes)).Append("\",\"files\":[");
        for (var index = 0; index < review.Files.Count; index++)
        {
            var file = review.Files[index];
            json.Append(index == 0 ? "{" : ",{").Append("\"path\":").Append(RecordJson.String(file.Path));
            foreach (var (name, data) in new[] { ("original", file.Original), ("intended", file.Intended), ("current", file.Current) })
            {
                if (data is not null) json.Append(",\"").Append(name).Append("\":\"").Append(Convert.ToBase64String(data)).Append('"');
            }
            json.Append('}');
        }
        json.Append("],\"choices\":{");
        var first = true;
        foreach (var file in review.Files)
        {
            json.Append(first ? "" : ",").Append(RecordJson.String(file.Path)).Append(':').Append(RecordJson.String(Raw(choices[file.Path])));
            first = false;
        }
        json.Append('}');
        if (drafts is { Count: > 0 })
        {
            json.Append(",\"drafts\":[");
            for (var index = 0; index < drafts.Count; index++)
            {
                json.Append(index == 0 ? "{" : ",{").Append("\"path\":").Append(RecordJson.String(drafts[index].Path))
                    .Append(",\"data\":\"").Append(Convert.ToBase64String(drafts[index].Data)).Append("\"}");
            }
            json.Append(']');
        }
        return Encoding.UTF8.GetBytes(json.Append('}').ToString());
    }

    /// <summary><c>recoveryCopies</c>: saved copies, newest first.</summary>
    public static List<VaultRecoveryCopy> Copies(string root)
    {
        var folder = VaultTransaction.Full(root, VaultTransaction.RecoveryFolder);
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFiles("*.json")
            .Where(file => file.LinkTarget is null)
            .Select(file => new VaultRecoveryCopy(VaultTransaction.RecoveryFolder + "/" + file.Name, file.LastWriteTimeUtc, file.Length))
            .OrderByDescending(copy => copy.Modified)
            .ToList();
    }

    /// <summary>Reads a recovery copy (Apple or Windows written).</summary>
    public static VaultRecoveryArchive ReadCopy(string root, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!VaultTransaction.Inside(path, VaultTransaction.RecoveryFolder))
        {
            throw new NoteOperationException("This is not a recovery copy.");
        }
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(VaultTransaction.Full(root, path)));
            var value = document.RootElement;
            if (!value.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetDouble() != 1)
            {
                throw new NoteOperationException("This recovery copy was made by a newer version of Zerus.");
            }
            var created = ReferenceDate.AddTicks((long)(value.GetProperty("created").GetDouble() * TimeSpan.TicksPerSecond));
            static byte[]? Data(JsonElement element, string name) =>
                element.TryGetProperty(name, out var data) && data.ValueKind == JsonValueKind.String ? Convert.FromBase64String(data.GetString()!) : null;
            var files = value.GetProperty("files").EnumerateArray()
                .Select(file => new VaultRecoveryFile(file.GetProperty("path").GetString()!, Data(file, "original"), Data(file, "intended"), Data(file, "current")))
                .ToList();
            var choices = new Dictionary<string, VaultRecoveryChoice>(StringComparer.Ordinal);
            foreach (var choice in value.GetProperty("choices").EnumerateObject())
            {
                choices[choice.Name] = choice.Value.GetString() switch
                {
                    "original" => VaultRecoveryChoice.Original,
                    "intended" => VaultRecoveryChoice.Intended,
                    _ => VaultRecoveryChoice.Current,
                };
            }
            var drafts = new List<VaultRecoveryDraft>();
            if (value.TryGetProperty("drafts", out var listed) && listed.ValueKind == JsonValueKind.Array)
            {
                foreach (var draft in listed.EnumerateArray())
                {
                    drafts.Add(new VaultRecoveryDraft(draft.GetProperty("path").GetString()!, Convert.FromBase64String(draft.GetProperty("data").GetString()!)));
                }
            }
            return new VaultRecoveryArchive(created, value.GetProperty("journalPath").GetString()!, files, choices) { Drafts = drafts };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new NoteOperationException("This recovery copy could not be read. It is kept unchanged.");
        }
    }

    /// <summary>The beginning of a version as text (256 KB, never splitting
    /// a character), or null for binary data (RecoveryVersionPreview).</summary>
    public static string? TextPreview(byte[] data, int limit = 256 * 1024)
    {
        ArgumentNullException.ThrowIfNull(data);
        var prefix = data.AsSpan(0, Math.Min(limit, data.Length));
        if (prefix.Contains((byte)0)) return null;
        var strict = new UTF8Encoding(false, true);
        for (var trim = 0; trim < 4 && trim <= prefix.Length; trim++)
        {
            try
            {
                return strict.GetString(prefix[..(prefix.Length - trim)]);
            }
            catch (DecoderFallbackException)
            {
            }
        }
        return null;
    }

    /// <summary><c>ByteCountFormatter</c> (file style) for the version rows.</summary>
    public static string Size(long bytes) => bytes switch
    {
        0 => "Zero KB",
        1 => "1 byte",
        < 1000 => bytes.ToString(CultureInfo.InvariantCulture) + " bytes",
        < 1_000_000 => Math.Round(bytes / 1000.0).ToString(CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };
}
