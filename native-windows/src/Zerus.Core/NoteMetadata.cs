using System.Security.Cryptography;
using System.Text;

namespace Zerus.Core;

public sealed record NoteMetadata(Guid? Id = null, bool Pinned = false, bool Archived = false);

public enum MetadataErrorKind
{
    UnterminatedFrontmatter,
    DuplicateKey,
    InvalidId,
    InvalidBoolean,
    LegacyKeyCollision,
}

public sealed class MetadataException(MetadataErrorKind kind, string? key = null, string? zerusKey = null)
    : Exception(Describe(kind, key, zerusKey))
{
    public MetadataErrorKind Kind { get; } = kind;
    public string? Key { get; } = key;
    public string? ZerusKey { get; } = zerusKey;

    private static string Describe(MetadataErrorKind kind, string? key, string? zerusKey) => kind switch
    {
        MetadataErrorKind.UnterminatedFrontmatter => "frontmatter is not terminated",
        MetadataErrorKind.DuplicateKey => $"reserved metadata key '{key}' appears more than once",
        MetadataErrorKind.InvalidId => $"'{key}' must contain a valid Zerus note ID",
        MetadataErrorKind.InvalidBoolean => $"'{key}' must be true or false",
        MetadataErrorKind.LegacyKeyCollision => $"legacy metadata key '{key}' conflicts with existing '{zerusKey}'",
        _ => kind.ToString(),
    };
}

public sealed record MetadataMigrationPlan(
    string BeforeRevision,
    string AfterRevision,
    NoteMetadata Metadata,
    string NextContent,
    bool Changed,
    bool IdAdded,
    int LegacyKeysRenamed);

public sealed record MigrationNoteInput(string Path, string Content, bool LegacyPinned, bool LegacyArchived);

public sealed record PlannedNoteMigration(string Path, MetadataMigrationPlan Plan);

public sealed class MetadataMigrationSummary
{
    public int NotesScanned { get; set; }
    public int NotesChanged { get; set; }
    public int IdsAdded { get; set; }
    public int PinnedAdded { get; set; }
    public int ArchivedAdded { get; set; }
    public int LegacyKeysRenamed { get; set; }
}

public sealed record MigrationIssue(string Code, string Path, IReadOnlyList<string> RelatedPaths, string Message);

public sealed class VaultMetadataMigrationPlan
{
    public MetadataMigrationSummary Summary { get; } = new();
    public List<PlannedNoteMigration> Notes { get; } = [];
    public List<MigrationIssue> Issues { get; } = [];
    public bool CanApply { get; set; }
}

/// <summary>Port of <c>zerus-core/src/metadata.rs</c>.</summary>
public static class Metadata
{
    public const string ZerusIdKey = "zerus-id";
    public const string ZerusPinnedKey = "zerus-pinned";
    public const string ZerusArchivedKey = "zerus-archived";
    private const string LegacyMetadataPrefix = "grimoire-";

    private readonly record struct FrontmatterSpan(
        string Raw,
        int OpeningOffset,
        int BodyOffset,
        int ClosingOffset,
        string Newline);

    private static FrontmatterSpan? SplitFrontmatter(string content)
    {
        var prefix = Frontmatter.BomPrefixLength(content);
        var logical = content[prefix..];
        int openingLength;
        string newline;
        if (logical.StartsWith("---\r\n", StringComparison.Ordinal))
        {
            (openingLength, newline) = (5, "\r\n");
        }
        else if (logical.StartsWith("---\n", StringComparison.Ordinal))
        {
            (openingLength, newline) = (4, "\n");
        }
        else
        {
            return null;
        }

        openingLength += prefix;
        var cursor = openingLength;
        while (cursor <= content.Length)
        {
            var found = content.IndexOf('\n', cursor);
            var next = found < 0 ? content.Length : found + 1;
            var lineEnd = next == content.Length ? content.Length : next - 1;
            var line = content[cursor..lineEnd].TrimEnd('\r');
            if (line.TrimEnd() is "---" or "...")
            {
                var bodyOffset = next < content.Length || content.EndsWith('\n') ? next : content.Length;
                return new FrontmatterSpan(content[openingLength..cursor], openingLength, bodyOffset, cursor, newline);
            }
            if (next >= content.Length)
            {
                break;
            }
            cursor = next;
        }
        throw new MetadataException(MetadataErrorKind.UnterminatedFrontmatter);
    }

    private static string? TopLevelKey(string line)
    {
        if (RustText.StartsWithWhitespace(line))
        {
            return null;
        }
        return RustText.SplitOnce(line, ':', out var key, out _) ? key.Trim() : null;
    }

    private static (string Content, int Renamed) RenameLegacyMetadataKeys(string content)
    {
        if (SplitFrontmatter(content) is not { } frontmatter)
        {
            return (content, 0);
        }
        var keys = RustText.Lines(frontmatter.Raw)
            .Select(TopLevelKey)
            .OfType<string>()
            .Select(RustText.AsciiLower)
            .ToHashSet(StringComparer.Ordinal);
        var renamed = 0;
        var nextRaw = new StringBuilder(frontmatter.Raw.Length);

        foreach (var segment in RustText.SplitInclusive(frontmatter.Raw, '\n'))
        {
            var line = segment.TrimEnd('\r', '\n');
            var ending = segment[line.Length..];
            if (TopLevelKey(line) is not { } rawKey)
            {
                nextRaw.Append(segment);
                continue;
            }
            var normalized = RustText.AsciiLower(rawKey);
            if (!normalized.StartsWith(LegacyMetadataPrefix, StringComparison.Ordinal))
            {
                nextRaw.Append(segment);
                continue;
            }
            var zerusKey = "zerus-" + normalized[LegacyMetadataPrefix.Length..];
            if (keys.Contains(zerusKey))
            {
                throw new MetadataException(MetadataErrorKind.LegacyKeyCollision, rawKey, zerusKey);
            }
            var colon = line.IndexOf(':');
            nextRaw.Append(zerusKey).Append(line[colon..]).Append(ending);
            renamed++;
        }

        if (renamed == 0)
        {
            return (content, 0);
        }
        var next = string.Concat(
            content[..frontmatter.OpeningOffset],
            nextRaw.ToString(),
            content[frontmatter.ClosingOffset..]);
        return (next, renamed);
    }

    private static List<(string Key, string Value)> ReservedValues(string raw)
    {
        var values = new List<(string Key, string Value)>();
        foreach (var line in RustText.Lines(raw))
        {
            if (RustText.StartsWithWhitespace(line))
            {
                continue;
            }
            if (!RustText.SplitOnce(line, ':', out var rawKey, out var rawValue))
            {
                continue;
            }
            var key = RustText.AsciiLower(rawKey.Trim());
            if (key is not (ZerusIdKey or ZerusPinnedKey or ZerusArchivedKey))
            {
                continue;
            }
            if (values.Any(existing => existing.Key == key))
            {
                throw new MetadataException(MetadataErrorKind.DuplicateKey, key);
            }
            values.Add((key, Frontmatter.Unquote(Frontmatter.WithoutComment(rawValue))));
        }
        return values;
    }

    private static bool ParseBool(string key, string value) => RustText.AsciiLower(value) switch
    {
        "true" => true,
        "false" or "" => false,
        _ => throw new MetadataException(MetadataErrorKind.InvalidBoolean, key),
    };

    /// <summary>Parses a note ID the way the Rust <c>uuid</c> crate does
    /// (hyphenated, simple, braced, or URN form).</summary>
    public static bool TryParseNoteId(string value, out Guid id)
    {
        var candidate = value.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase) ? value[9..] : value;
        return Guid.TryParseExact(candidate, "D", out id)
            || Guid.TryParseExact(candidate, "N", out id)
            || Guid.TryParseExact(candidate, "B", out id);
    }

    public static NoteMetadata ReadNoteMetadata(string content)
    {
        if (SplitFrontmatter(content) is not { } frontmatter)
        {
            return new NoteMetadata();
        }
        Guid? id = null;
        bool pinned = false, archived = false;
        foreach (var (key, value) in ReservedValues(frontmatter.Raw))
        {
            switch (key)
            {
                case ZerusIdKey:
                    if (!TryParseNoteId(value, out var parsed))
                    {
                        throw new MetadataException(MetadataErrorKind.InvalidId, key);
                    }
                    id = parsed;
                    break;
                case ZerusPinnedKey:
                    pinned = ParseBool(key, value);
                    break;
                case ZerusArchivedKey:
                    archived = ParseBool(key, value);
                    break;
            }
        }
        return new NoteMetadata(id, pinned, archived);
    }

    /// <summary>Reads metadata, returning defaults for malformed headers
    /// (Rust <c>unwrap_or_default</c>).</summary>
    public static NoteMetadata ReadNoteMetadataOrDefault(string content)
    {
        try
        {
            return ReadNoteMetadata(content);
        }
        catch (MetadataException)
        {
            return new NoteMetadata();
        }
    }

    public static string ContentRevision(string content) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static string AppendMetadataLines(string content, List<string> lines)
    {
        if (lines.Count == 0)
        {
            return content;
        }
        if (SplitFrontmatter(content) is { } frontmatter)
        {
            var next = new StringBuilder(content.Length + lines.Sum(line => line.Length) + 8);
            next.Append(content, 0, frontmatter.ClosingOffset);
            if (next.Length == 0 || next[^1] != '\n')
            {
                next.Append(frontmatter.Newline);
            }
            next.Append(string.Join(frontmatter.Newline, lines));
            next.Append(frontmatter.Newline);
            next.Append(content, frontmatter.ClosingOffset, content.Length - frontmatter.ClosingOffset);
            return next.ToString();
        }
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var prefix = Frontmatter.BomPrefixLength(content);
        return $"{content[..prefix]}---{newline}{string.Join(newline, lines)}{newline}---{newline}{content[prefix..]}";
    }

    /// <summary>Plans the hidden metadata changes for one note without writing
    /// anything. Existing valid IDs and explicit metadata win. Legacy
    /// pinned/archive state is only added when the corresponding reserved key
    /// is absent. Archived notes are never migrated as pinned. With
    /// <paramref name="tidyFlags"/> (CLI setup), <c>zerus-pinned</c> and
    /// <c>zerus-archived</c> are rewritten as plain <c>true</c>/<c>false</c>.</summary>
    public static MetadataMigrationPlan PlanNoteMetadataMigration(
        string content,
        Guid generatedId,
        bool legacyPinned,
        bool legacyArchived,
        bool tidyFlags = false)
    {
        var (renamedContent, legacyKeysRenamed) = RenameLegacyMetadataKeys(content);
        var current = ReadNoteMetadata(renamedContent);
        var existingValues = SplitFrontmatter(renamedContent) is { } frontmatter
            ? ReservedValues(frontmatter.Raw)
            : [];
        bool HasKey(string needle) => existingValues.Any(entry => entry.Key == needle);

        var lines = new List<string>();
        var id = current.Id ?? generatedId;
        if (current.Id is null)
        {
            lines.Add($"{ZerusIdKey}: {id:D}");
        }
        if (legacyArchived && !HasKey(ZerusArchivedKey))
        {
            lines.Add($"{ZerusArchivedKey}: true");
        }
        if (legacyPinned && !legacyArchived && !current.Archived && !HasKey(ZerusPinnedKey))
        {
            lines.Add($"{ZerusPinnedKey}: true");
        }

        var nextContent = AppendMetadataLines(renamedContent, lines);
        if (tidyFlags)
        {
            nextContent = TidyFlags(nextContent);
        }
        return new MetadataMigrationPlan(
            BeforeRevision: ContentRevision(content),
            AfterRevision: ContentRevision(nextContent),
            Metadata: ReadNoteMetadata(nextContent),
            NextContent: nextContent,
            Changed: !string.Equals(nextContent, content, StringComparison.Ordinal),
            IdAdded: current.Id is null,
            LegacyKeysRenamed: legacyKeysRenamed);
    }

    /// <summary>MacCLISetup <c>cliMetadataReview</c>: each present
    /// <c>zerus-pinned</c>/<c>zerus-archived</c> value (true, false or empty,
    /// any case or quoting) is written as a plain checkbox value.</summary>
    private static string TidyFlags(string content)
    {
        foreach (var key in new[] { ZerusPinnedKey, ZerusArchivedKey })
        {
            var current = new AppleFrontmatter(content);
            if (current.Entry(key) is not { Value: { } value })
            {
                continue;
            }
            var text = value.Display.ToLowerInvariant();
            if (text is not ("true" or "false" or ""))
            {
                throw new MetadataException(MetadataErrorKind.InvalidBoolean, key);
            }
            content = current.Setting(key, new AppleValue(AppleValueKind.Checkbox, text == "true" ? "true" : "false", []));
        }
        return content;
    }

    /// <summary>Builds a vault-wide preview. It does not write files and marks
    /// the plan as blocked when malformed or duplicate reserved metadata needs
    /// review.</summary>
    public static VaultMetadataMigrationPlan PlanVaultMetadataMigration(IReadOnlyList<MigrationNoteInput> notes, bool tidyFlags = false)
    {
        var result = new VaultMetadataMigrationPlan();
        result.Summary.NotesScanned = notes.Count;
        var idPaths = new Dictionary<Guid, List<string>>();

        foreach (var note in notes)
        {
            MetadataMigrationPlan plan;
            try
            {
                // Random (version 4) IDs, like the Apple apps' UUID().
                plan = PlanNoteMetadataMigration(note.Content, Guid.NewGuid(), note.LegacyPinned, note.LegacyArchived, tidyFlags);
            }
            catch (MetadataException error)
            {
                result.Issues.Add(new MigrationIssue("invalid_metadata", note.Path, [], error.Message));
                continue;
            }
            var beforeMetadata = ReadNoteMetadataOrDefault(note.Content);
            if (plan.Metadata.Id is { } planned)
            {
                if (!idPaths.TryGetValue(planned, out var paths))
                {
                    idPaths[planned] = paths = [];
                }
                paths.Add(note.Path);
            }
            if (plan.Changed)
            {
                result.Summary.NotesChanged++;
                if (plan.IdAdded)
                {
                    result.Summary.IdsAdded++;
                }
                result.Summary.LegacyKeysRenamed += plan.LegacyKeysRenamed;
                if (note.LegacyPinned && !note.LegacyArchived && !beforeMetadata.Pinned && plan.Metadata.Pinned)
                {
                    result.Summary.PinnedAdded++;
                }
                if (note.LegacyArchived && !beforeMetadata.Archived && plan.Metadata.Archived)
                {
                    result.Summary.ArchivedAdded++;
                }
            }
            result.Notes.Add(new PlannedNoteMigration(note.Path, plan));
        }

        foreach (var paths in idPaths.Values.Where(paths => paths.Count > 1))
        {
            foreach (var path in paths)
            {
                result.Issues.Add(new MigrationIssue(
                    "duplicate_id",
                    path,
                    paths.Where(candidate => candidate != path).ToArray(),
                    "another note in this vault has the same Zerus ID"));
            }
        }

        var sortedNotes = result.Notes.OrderBy(note => note.Path, ScalarOrdinalComparer.Instance).ToList();
        result.Notes.Clear();
        result.Notes.AddRange(sortedNotes);
        var sortedIssues = result.Issues.OrderBy(issue => issue.Path, ScalarOrdinalComparer.Instance).ToList();
        result.Issues.Clear();
        result.Issues.AddRange(sortedIssues);
        result.CanApply = result.Issues.Count == 0;
        return result;
    }
}
