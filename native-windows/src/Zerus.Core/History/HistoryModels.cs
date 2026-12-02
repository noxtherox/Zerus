namespace Zerus.Core.History;

public enum HistoryEntryKind
{
    /// <summary>An automatic version in <c>.zerus/history/notes/</c>.</summary>
    Automatic,

    /// <summary>A deliberate numbered revision in
    /// <c>.zerus/revisions/notes/&lt;id&gt;/index.json</c> (read-only here).</summary>
    Revision,
}

/// <summary>A saved version of a note, as the Mac “Revisions &amp; history”
/// window lists it.</summary>
public sealed class HistoryEntry
{
    public required HistoryEntryKind Kind { get; init; }
    public required string NotePath { get; init; }
    public required string Id { get; init; }
    public string? ParentId { get; init; }

    /// <summary>The stored ISO 8601 timestamp, exactly as written.</summary>
    public required string Timestamp { get; init; }
    public DateTimeOffset? Date { get; init; }

    /// <summary><c>mobile</c> (Mac/iPhone saves), <c>desktop</c> (Windows),
    /// <c>browser</c>, <c>external</c>, <c>restore</c>, <c>ai</c>…</summary>
    public string Source { get; init; } = string.Empty;
    public bool Kept { get; init; }
    public string? Label { get; init; }
    public bool Checkpoint { get; init; }
    public int Depth { get; init; }

    /// <summary>On a branch that is not an ancestor of the newest version.</summary>
    public bool Alternate { get; init; }

    /// <summary>Missing text or image data: it can be viewed (when it has
    /// text) but not restored.</summary>
    public bool Incomplete { get; init; }

    /// <summary>Revision number (v1, v2…) for <see cref="HistoryEntryKind.Revision"/>.</summary>
    public int? Number { get; init; }

    /// <summary>The current revision (its text is the live note).</summary>
    public bool Current { get; init; }

    /// <summary>The Mac list title: the label, else the timestamp (or
    /// <c>v3 · current</c> for revisions).</summary>
    public string Title => Kind == HistoryEntryKind.Revision
        ? "v" + Number + (Current ? " · current" : string.Empty)
        : Label ?? Timestamp;

    /// <summary>The Mac list detail line.</summary>
    public string Detail => Kind == HistoryEntryKind.Revision
        ? Timestamp
        : (Source == "mobile" ? "Apple app" : Source) + (Kept ? " · kept" : string.Empty) + (Incomplete ? " · incomplete" : string.Empty);

    internal string? Content { get; init; }
    internal string? RecordPath { get; init; }
    internal byte[]? RecordBytes { get; init; }
    internal IReadOnlyList<Dictionary<string, object?>> Images { get; init; } = [];
}

/// <summary>The result of <see cref="NoteHistory.List"/>.</summary>
public sealed class HistoryListing
{
    public required string NotePath { get; init; }
    public string? NoteId { get; init; }

    /// <summary>Automatic versions, newest first.</summary>
    public required IReadOnlyList<HistoryEntry> Versions { get; init; }

    /// <summary>Deliberate revisions, oldest first (the Mac order).</summary>
    public required IReadOnlyList<HistoryEntry> Revisions { get; init; }

    /// <summary>Records that were preserved but could not be used.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Why automatic history is unavailable, when it is.</summary>
    public string? HistoryIssue { get; init; }

    /// <summary>Why revisions are unavailable, when they are.</summary>
    public string? RevisionIssue { get; init; }
    public required HistorySettings Settings { get; init; }
}

/// <summary><c>.zerus/history-settings.json</c>: automatic capture and how
/// many unkept checkpoint families each note keeps (null: unlimited).</summary>
/// <summary>An image snapshot a reviewed restore copies into the vault.</summary>
public sealed record HistoryRestoreFile(string Path, byte[] Bytes);

/// <summary>A reviewed restore of an automatic version
/// (<see cref="NoteHistory.PrepareRestore"/>): nothing is written until
/// <see cref="NoteHistory.ApplyRestore"/>.</summary>
public sealed class HistoryRestorePlan
{
    public required string NotePath { get; init; }
    public required HistoryEntry Entry { get; init; }
    public required string ExpectedRevision { get; init; }

    /// <summary>The note as it is now.</summary>
    public required string Current { get; init; }

    /// <summary>The note after confirmation.</summary>
    public required string Content { get; init; }

    /// <summary>New <c>assets/restored-…</c> copies of the version's frozen images.</summary>
    public required IReadOnlyList<HistoryRestoreFile> Files { get; init; }
}

public sealed record HistorySettings(bool Enabled, int? CheckpointLimit)
{
    public static readonly HistorySettings Default = new(true, 10);
}

/// <summary>What <see cref="NoteHistory.RecordSave"/> did.</summary>
public sealed record HistorySaveResult(int AddedVersions, int RemovedVersions, int RemovedBlobs, string? Skipped)
{
    internal static HistorySaveResult Skip(string reason) => new(0, 0, 0, reason);
}

public enum HistoryDifferenceKind
{
    Same,
    Added,
    Removed,
}

public sealed record HistoryDifferenceLine(int Index, HistoryDifferenceKind Kind, string Text, int? Before, int? After);

public sealed record HistoryDifferenceReport(IReadOnlyList<HistoryDifferenceLine> Lines, bool Coarse)
{
    public int Added => Lines.Count(line => line.Kind == HistoryDifferenceKind.Added);
    public int Removed => Lines.Count(line => line.Kind == HistoryDifferenceKind.Removed);
}

public sealed record HistoryHighlight(string Prefix, string Changed, string Suffix);
